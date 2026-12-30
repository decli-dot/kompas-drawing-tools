using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace KompasDrawingTools;

internal static class IgesFile
{
    internal static void Check(string path)
    {
        using var file = File.OpenRead(path);
        Validate(file, prepare: false);
    }

    // Only invoked on the newly generated staging file, before publication.
    internal static void Prepare(string path, bool requireSolid = false)
    {
        FileStream? opened = null;
        PreferencesStore.RetryReplacement(_ =>
            opened = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read),
            "Временный файл IGES занят. Повторите выгрузку.");
        using var file = opened!;
        var preferences = Validate(file, prepare: true, requireSolid: requireSolid);
        file.Position = 0;
        PrepareHeader(file);
        // PREF=3 gives the importer the choice of the UV or 3D curve. Keep the
        // original points, parameterization, references and model tolerance.
        foreach (long offset in preferences)
        {
            file.Position = offset;
            file.WriteByte((byte)'3');
        }
    }

    private static void ReadRecord(FileStream file, byte[] row)
    {
        int n = 0;
        while (n < row.Length)
        {
            int read = file.Read(row, n, row.Length - n);
            if (read == 0) throw new InvalidDataException("Неполная запись IGES.");
            n += read;
        }
        int end = file.ReadByte();
        if (end == '\r') end = file.ReadByte();
        if (end != '\n' && end >= 0)
            throw new InvalidDataException("Неверная длина записи IGES.");
    }

    // KOMPAS writes the full temporary path into Global parameter 4.
    private static void PrepareHeader(FileStream file)
    {
        var offsets = new List<long>();
        var header = new List<byte>();
        var row = new byte[80];
        for (int i = 0; i < 1024; i++)
        {
            long offset = file.Position;
            ReadRecord(file, row);
            if (row[72] == 'D') break;
            if (row[72] == 'G')
            {
                offsets.Add(offset);
                for (int j = 0; j < 72; j++) header.Add(row[j]);
            }
            else if (row[72] != 'S' || offsets.Count != 0) throw Invalid();
        }

        // IGES 5.3, 2.2.2.3 and 2.2.4.3.4. The product ID can contain
        // delimiters. Count bytes across physical records without transcoding.
        byte[] bytes = header.ToArray();
        string global = Encoding.ASCII.GetString(bytes);
        int cursor = global.StartsWith("1H,,1H;,", StringComparison.Ordinal) ? 8 :
            global.StartsWith(",,", StringComparison.Ordinal) ? 2 : throw Invalid();
        ReadString(); // product ID
        int start = ReadString();
        int length = cursor - start - 1;
        if (length == 0) throw Invalid();
        int name = cursor - 1;
        while (name > start && bytes[name - 1] != '\\' && bytes[name - 1] != '/') name--;
        if (name != start)
        {
            int keep = cursor - 1 - name;
            if (keep <= 0) throw Invalid();
            Buffer.BlockCopy(bytes, name, bytes, start, keep);
            for (int i = keep; i < length; i++) bytes[start + i] = (byte)' ';
        }

        // Edit only data columns. Keep the original encoding of the product
        // and organization, and all physical record offsets.
        PrepareGlobalFields(global, cursor, bytes);
        for (int i = 0; i < offsets.Count; i++)
        {
            int from = i * 72, end = from + 72;
            while (from < end && bytes[from] == header[from]) from++;
            if (from == end) continue;
            while (bytes[end - 1] == header[end - 1]) end--;
            file.Position = offsets[i] + from % 72;
            file.Write(bytes, from, end - from);
        }

        int ReadString()
        {
            while (cursor < global.Length && global[cursor] == ' ') cursor++;
            if (cursor < global.Length && global[cursor] == ',') return cursor++;
            int h = global.IndexOf('H', cursor);
            if (h <= cursor || !int.TryParse(global.Substring(cursor, h - cursor), NumberStyles.None,
                CultureInfo.InvariantCulture, out int size) || size >= global.Length - h - 1) throw Invalid();
            cursor = h + 1 + size;
            if (global[cursor++] != ',') throw Invalid();
            return h + 1;
        }

        static InvalidDataException Invalid() =>
            new("Не удалось проверить имя файла в заголовке IGES. Проверьте формат конвертера КОМПАСа.");
    }

    // The author (Global 21) can come from either the model or the Windows
    // account. Locate it even if both converter dates are already valid.
    private static void PrepareGlobalFields(string global, int cursor, byte[] bytes)
    {
        const string placeholder = "16H-17741130:";
        int generated = -1;
        for (int field = 5; field <= 25; field++)
        {
            while (cursor < global.Length && global[cursor] == ' ') cursor++;
            int token = cursor;
            // A comma or semicolon inside a counted string is literal data.
            while (cursor < global.Length && global[cursor] >= '0' && global[cursor] <= '9') cursor++;
            if (cursor < global.Length && global[cursor] == 'H')
            {
                if (!int.TryParse(global.Substring(token, cursor - token), NumberStyles.None,
                    CultureInfo.InvariantCulture, out int size) || size >= global.Length - cursor - 1)
                {
                    if (field <= 21) throw InvalidAuthor();
                    return;
                }
                cursor += 1 + size;
            }
            else
            {
                while (cursor < global.Length && global[cursor] != ',' && global[cursor] != ';') cursor++;
            }
            int end = cursor;
            while (cursor < global.Length && global[cursor] == ' ') cursor++;
            if (cursor >= global.Length || (global[cursor] != ',' && global[cursor] != ';'))
            {
                if (field <= 21) throw InvalidAuthor();
                return;
            }

            if (field == 21)
            {
                // Omit the entire string, including its byte count. Blanks
                // before the delimiter leave the next field in place.
                for (int i = token; i < end; i++) bytes[i] = (byte)' ';
                if (generated < 0) return;
            }
            if (field < 25 && global[cursor] == ';') return;

            // KOMPAS v23 can write a negative year in Global 18. Only
            // recover this exact placeholder from the model clock (25).
            if (field == 18 && cursor - token == 19 &&
                string.CompareOrdinal(global, token, placeholder, 0, placeholder.Length) == 0)
                generated = token;
            if (field == 25)
            {
                if (cursor - token != 16 || string.CompareOrdinal(global, token, "13H", 0, 3) != 0) return;
                string date = global.Substring(token + 3, 13);
                if (!DateTime.TryParseExact(date, "yyMMdd':'HHmmss", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var model)) return;

                // Preserve both observed times, including a rollover at midnight.
                var created = model;
                if (string.CompareOrdinal(global, generated + placeholder.Length, global, token + 10, 6) != 0)
                {
                    created = model.AddSeconds(1);
                    string clock = created.ToString("HHmmss", CultureInfo.InvariantCulture);
                    if (string.CompareOrdinal(global, generated + placeholder.Length, clock, 0, 6) != 0) return;
                }

                // The shorter date frees three columns. Leave them as leading
                // blanks on numeric parameter 19 without shifting other fields.
                string stamp = "13H" + created.ToString("yyMMdd.HHmmss", CultureInfo.InvariantCulture) + ",   ";
                Encoding.ASCII.GetBytes(stamp, 0, stamp.Length, bytes, generated);
                bytes[token + 9] = (byte)'.';
            }
            cursor++;
        }

        static InvalidDataException InvalidAuthor() =>
            new("Не удалось проверить поле автора в заголовке IGES. Проверьте формат конвертера КОМПАСа.");
    }

    // Verify the uncompressed, ordered records emitted by the KOMPAS solid
    // converter. Every pair of directory records owns one range of parameters.
    private static List<long> Validate(FileStream file, bool prepare, bool requireSolid = false)
    {
        const string sections = "SGDPT";
        var counts = new int[sections.Length];
        var entries = new List<(int Type, int End)>();
        var preferences = new List<long>();
        var line = new byte[80];
        int index = -1, type = 0, owner = 0, last = 0;
        bool surface = false, solid = false;
        long length = file.Length;
        // Keep the 80-byte record in its original encoding. The hot path only
        // needs fixed-position digits and one ASCII section letter.
        for (long start = 0; start < length; start = file.Position)
        {
            ReadRecord(file, line);
            char section = (char)line[72];
            int next = sections.IndexOf(section);
            if (next < 0 || next < index || next > index + 1) break;
            index = next;
            int number = ++counts[index];
            if (Positive(line, 73, 7) != number) break;
            if (section == 'D')
            {
                if ((number & 1) != 0)
                {
                    type = Positive(line, 0, 8);
                    if (type == 0 || Positive(line, 8, 8) != last + 1) break;
                    surface |= type is 108 or 114 or 118 or 120 or 122 or 128 or 140 or 143 or 144
                        or 186 or 190 or 192 or 194 or 196 or 198 or 510;
                }
                else
                {
                    int count = Positive(line, 24, 8);
                    if (Positive(line, 0, 8) != type || count == 0 || count > 9999999 - last) break;
                    last += count;
                    entries.Add((type, last));
                }
            }
            else if (section == 'P')
            {
                if ((counts[2] & 1) != 0 || owner >= entries.Count ||
                    Positive(line, 64, 8) != owner * 2 + 1) break;
                int prior = owner == 0 ? 0 : entries[owner - 1].End;
                if (requireSolid && entries[owner].Type == 186 && number == prior + 1)
                {
                    // The first pointer of each manifold solid must refer to
                    // an outer shell. An unrelated shell in the file is not enough.
                    string[] fields = Encoding.ASCII.GetString(line, 0, 64).Split(',');
                    int shell = fields.Length >= 4 && fields[0] == "186" ? Entry(fields[1]) : -1;
                    if (solid || shell < 0 || entries[shell].Type != 514)
                        throw new InvalidDataException("В IGES гнутого профиля не подтверждено одно тело с внешней оболочкой.");
                    solid = true;
                }
                if (number == entries[owner].End)
                {
                    if (prepare && entries[owner].Type == 142 && number == prior + 1)
                    {
                        int offset = Preference(line);
                        if (offset >= 0) preferences.Add(start + offset);
                    }
                    owner++;
                }
            }
            else if (section == 'T')
            {
                if (!surface || number != 1 || file.Position != length || owner != entries.Count) break;
                for (int i = 0; i < 4; i++)
                    if (line[8 * i] != sections[i] || Positive(line, 8 * i + 1, 7) != counts[i])
                        throw new InvalidDataException("В IGES расходятся размеры разделов.");
                // The converter can report success for a surface-only file.
                // In solid mode require one manifold solid and its B-rep entities.
                if (requireSolid && (!solid || !entries.Exists(e => e.Type == 510) ||
                    !entries.Exists(e => e.Type == 508) || !entries.Exists(e => e.Type == 504) ||
                    !entries.Exists(e => e.Type == 502)))
                    throw new InvalidDataException("В IGES гнутого профиля не подтверждено одно тело с топологией.");
                return preferences;
            }
        }
        throw new InvalidDataException("Конвертер не сформировал полный файл IGES с поверхностями.");

        // IGES 5.3, type 142. Match only the v23 single-record form with two
        // distinct composite curves on a surface of revolution or a B-spline
        // surface. Do not interpret continuation records as new entities.
        int Preference(byte[] row)
        {
            string data = Encoding.ASCII.GetString(row, 0, 64).TrimEnd(' ');
            if (!data.StartsWith("142,0,", StringComparison.Ordinal) ||
                !data.EndsWith(",1;", StringComparison.Ordinal)) return -1;
            string[] fields = data.Split(',');
            if (fields.Length != 6) return -1;
            int surfaceId = Entry(fields[2]), uv = Entry(fields[3]), space = Entry(fields[4]);
            if (surfaceId < 0 || uv < 0 || space < 0 || uv == space) return -1;
            return (entries[surfaceId].Type is 120 or 128) && entries[uv].Type == 102 &&
                entries[space].Type == 102 ? data.Length - 2 : -1;
        }

        int Entry(string value)
        {
            if (value.Length > 7 || !int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int id)) return -1;
            return (id & 1) == 1 && id / 2 < entries.Count ? id / 2 : -1;
        }

        static int Positive(byte[] row, int start, int width)
        {
            int end = start + width, value = 0;
            while (start < end && row[start] == ' ') start++;
            for (; start < end; start++)
            {
                int digit = row[start] - '0';
                if (digit < 0 || digit > 9) return 0;
                value = value * 10 + digit;
            }
            return value;
        }
    }
}
