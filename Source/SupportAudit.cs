using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using ICSharpCode.SharpZipLib.Zip.Compression;

namespace KompasDrawingTools;

// A successful SetPropertyValue is insufficient: KOMPAS also stores the
// previous drawing path, a preview caption and compressed model records.
internal sealed class SupportAudit
{
    private static readonly Regex NumberFragment = new(@"\.\d{2,4}\.\d{2}", RegexOptions.CultureInvariant);
    private static readonly Regex Link = new(@"\.(?:cdw|spw)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex DrawingNumber = new(@"(?<![\p{L}\d])(?:[А-ЯA-Z]{1,6}\.\d{2,4}|\d{3}\.\d{2})\.\d{2,3}(?:\.\d{2,3}){0,2}\.\d{3}(?!\d)", RegexOptions.CultureInvariant);
    // A material description and a title can share a short word. In native
    // specification text KOMPAS uses U+0001 between the stock and its size.
    private const RegexOptions TermOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex Stock = new(@"\G(?:Труба|Профиль|Лист|Круг|Уголок|Швеллер|Полоса)(?=\s+(?:\([^()\r\n]{1,120}\)\s+|\d{1,5}(?:[.,]\d+)?(?:[хx×]\d{1,5}(?:[.,]\d+)?){1,2}[- \w.,()]{0,70})(?:ГОСТ|ТУ)\s+\d)" +
        @"|\G(?<=Спецификация\. Первый )лист(?=\. ГОСТ (?:Р )?2\.106-)" +
        @"|\G(?<=перв\. )лист(?=\.cdt\b)" +
        @"|\GТруба(?=@/Труба\$d\d)" +
        @"|\G(?<=valueVariant id=""1"" value="")Деталь(?=""\s*/>)" +
        @"|\GДеталь(?=-заготовка(?:\x00|\u8000|""|$)| \(локальная\)\.m3d)" +
        @"|\G(?<=Зеркальная )деталь\b" +
        @"|\G(?<=\bitemName0"" value="")(?:Шайба|Тройник|Отвод)(?="" type=""string"" sortKey=)" +
        @"|\G(?<=174963986747"" value="")(?:Шайба|Тройник|Отвод)(?="" type=""string"" />)" +
        @"|\GPart(?=:(?:Root|[_A-F0-9]{12,}))", TermOptions);
    private static readonly Regex NativeTerm = new(
        @"\G(?:Труба|Профиль|Лист|Круг|Уголок|Швеллер|Полоса)(?=\x01\d{1,5}(?:[.,]\d+)?(?:\s*[хx×]\s*\d{1,5}(?:[.,]\d+)?){1,3}\s+(?:ГОСТ|ТУ)\s+\d)" +
        @"|\G(?<=\\Wireframe3D\.rtw\t)Каркас(?= 3D)" +
        @"|\G(?<=\x00Трехмерный )каркас(?=:\d+\x00)" +
        @"|\G(?<=Плоскость через )ребро(?= и (?:точку|грань|вершину))" +
        @"|\G(?<=Ось через |Прямое )ребро(?=\x00|\u8000|\uff00)" +
        @"|\GРебро(?= жесткости| усиления)" +
        @"|\G(?<=\x01\x05\x00|\x01\x06\x00 |\x00\x06\x00 )Ребро(?=\x00|\u8000)" +
        @"|\G(?<=\x01\x08\x00)Пластина(?=\u8000\xff)" +
        @"|\GТруба(?=.\x00metalStructParamdisplayName)" +
        @"|\GПластина(?=.\x00(?:surface)?plateParamdisplayName)" +
        @"|\GШайба(?= (?:[СC] )?[\d.Л Х]{0,20}ГОСТ \d|[-]шайба|[-]пружинная)" +
        @"|\G(?<=Болт-|пружинная |шайба-)шайба(?=\x00| ГОСТ|,гайка)" +
        @"|\GУголок(?= равнополочный по ГОСТ \d)", TermOptions);
    internal SupportAudit(IEnumerable<SupportPrivacy.Model> models)
    {
        var codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in models)
        {
            codes.Add(Path.GetFileName(file.Input.Source));
            foreach (var i in file.AllIdentities)
            {
                if ((i.Key == null || i.Key.StartsWith("@", StringComparison.Ordinal) || !string.IsNullOrWhiteSpace(i.StructuredCode)) &&
                    !Regex.IsMatch(i.Code, @"^-\d{1,3}$"))
                    codes.Add(ExportFiles.WithoutCode(i.Code));
                if (!i.KeepTitle) names.Add(i.Title.Trim());
            }
        }
        foreach (string code in codes) Add(code, false);
        foreach (string title in names) Add(title, true);
        for (int i = 0; i < first.Length; i++)
            first[i] = first[char.ToUpperInvariant((char)i)];
    }

    // Scan all identifiers together. A regex with hundreds of alternatives
    // timed out on large binary models and on identical prefixes of part codes.
    private sealed class Prefix
    {
        internal readonly Dictionary<char, Prefix> Next = new();
        internal bool Code, Title;
    }
    private readonly Prefix?[] first = new Prefix?[char.MaxValue + 1];

    private void Add(string text, bool title)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        var node = first[char.ToUpperInvariant(text[0])] ??= new Prefix();
        for (int i = 1; i < text.Length; i++)
        {
            char key = char.ToUpperInvariant(text[i]);
            if (!node.Next.TryGetValue(key, out var next)) node.Next[key] = next = new Prefix();
            node = next;
        }
        if (title) node.Title = true;
        else node.Code = true;
    }

    private static readonly Regex MaterialName = new(@"^[А-ЯЁA-Z]{1,6}-\d{1,4} ГОСТ \d{3,6}-\d{2,4}$", TermOptions);

    internal bool Sensitive(string text, bool native, bool codesOnly = false)
    {
        for (int i = 0; i < text.Length; i++)
        {
            var node = first[text[i]];
            if (node == null) continue;
            int end = i + 1;
            while (true)
            {
                if (node.Code) return true;
                if (!codesOnly && node.Title && (i == 0 || !char.IsLetterOrDigit(text[i-1])) &&
                    (end == text.Length || !char.IsLetterOrDigit(text[end]) && text[end] != '$') &&
                    Stock.Match(text, i).Length != end - i &&
                    (!native || NativeTerm.Match(text, i).Length != end - i)) return true;
                if (end == text.Length || !node.Next.TryGetValue(char.ToUpperInvariant(text[end++]), out node)) break;
            }
        }
        return text.IndexOf('.') >= 0 && (Link.IsMatch(text) ||
            NumberFragment.IsMatch(text) && DrawingNumber.IsMatch(text));
    }

    internal void Check(string text, string field, bool native = false)
    {
        if (Sensitive(text, native))
            throw new UserInputException($"В копии остались исходные данные ({field}). Передача остановлена.");
    }

    private void CheckBytes(byte[] bytes, string field, bool native = false)
    {
        Check(Encoding.UTF8.GetString(bytes), field, native);
        Check(Encoding.GetEncoding(1251).GetString(bytes), field, native);
        foreach (var encoding in new[] { Encoding.Unicode, Encoding.BigEndianUnicode })
        {
            Check(encoding.GetString(bytes), field, native);
            if (bytes.Length > 1) Check(encoding.GetString(bytes, 1, bytes.Length - 1), field, native);
        }
    }

    internal void Verify(string file, CancellationToken token)
    {
        AppDomain.CurrentDomain.AssemblyResolve += SupportArchive.Resolve;
        try
        {
            using var input = File.OpenRead(file);
            long limit = 256_000_000;
            VerifyModel(input, ref limit, 0, token);
        }
        finally { AppDomain.CurrentDomain.AssemblyResolve -= SupportArchive.Resolve; }
    }

    private void VerifyModel(Stream input, ref long limit, int depth, CancellationToken token)
    {
        if (depth > 16) throw new UserInputException("Слишком много уровней вложения моделей.");
        foreach (var entry in SupportModelArchive.Read(input, ref limit, token))
        {
            token.ThrowIfCancellationRequested();
            Check(entry.FullName, "имя раздела");
            var bytes = entry.Data;
            if (SupportModels.IsModel(entry.FullName))
            {
                using var part = new MemoryStream(bytes, false);
                VerifyModel(part, ref limit, depth + 1, token);
            }
            else if (entry.FullName == "Contents")
                CheckBlocks(bytes, ref limit, token);
            else if (bytes.Length >= 2 && bytes[0] == 254 && bytes[1] == 255)
            {
                string text = Encoding.BigEndianUnicode.GetString(bytes);
                if (entry.FullName == "MetaProductInfo" && Sensitive(text, false))
                {
                    // An insulation or pipe part can be named exactly after the
                    // material. Match this exception only inside material.name.
                    using var source = new MemoryStream(bytes, false);
                    var xml = XDocument.Load(source, LoadOptions.PreserveWhitespace);
                    foreach (var prop in xml.Descendants("property"))
                        if ((string?)prop.Attribute("id") == "name" && (string?)prop.Parent?.Attribute("id") == "material" &&
                            prop.Attribute("value") is XAttribute value && MaterialName.IsMatch(value.Value) &&
                            !Sensitive(value.Value, false, codesOnly: true)) value.Value = "";
                    text = xml.ToString(SaveOptions.DisableFormatting);
                }
                Check(text, entry.FullName);
            }
            else
            {
                CheckBytes(bytes, entry.FullName);
            }
        }
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void CheckBlocks(byte[] bytes, ref long limit, CancellationToken token)
    {
        var buffer = new byte[32768];
        int read = 0, start = 0;
        for (int pos = 0; pos + 6 < bytes.Length; pos++)
        {
            if (bytes[pos] != 0x78 || (0x7800 + bytes[pos + 1]) % 31 != 0) continue;
            token.ThrowIfCancellationRequested();
            var decoder = new Inflater();
            decoder.SetInput(bytes, pos, bytes.Length - pos);
            using var output = new MemoryStream();
            try
            {
                while (!decoder.IsFinished)
                {
                    int n = decoder.Inflate(buffer);
                    if (n == 0) break;
                    if ((limit -= n) < 0) throw new UserInputException("Превышен объём проверки геометрии.");
                    output.Write(buffer, 0, n);
                }
            }
            catch (ICSharpCode.SharpZipLib.SharpZipBaseException) { continue; }
            if (!decoder.IsFinished) continue;
            // Compressed data are not text. A short name may appear by
            // chance inside DEFLATE. Check the decoded bytes and every gap.
            if (pos > start) CheckBytes(new ArraySegment<byte>(bytes, start, pos - start).ToArray(), "Contents");
            read++;
            CheckBytes(output.ToArray(), "Contents · геометрия", native: true);
            pos += checked((int)decoder.TotalIn) - 1;
            start = pos + 1;
        }
        if (start < bytes.Length) CheckBytes(new ArraySegment<byte>(bytes, start, bytes.Length - start).ToArray(), "Contents");
        if (read == 0) throw new UserInputException("Не удалось проверить историю построения копии.");
    }
}
