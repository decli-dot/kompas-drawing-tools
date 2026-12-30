using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace KompasDrawingTools;

internal static class IgesHeader
{
    // KOMPAS writes the full local path of our temporary file into Global
    // parameter 4, including the user's home directory or a network share.
    // Work only on our new staging file, before validation, caching and publish.
    internal static void RemoveWorkingFolder(string path)
    {
        FileStream? opened = null;
        PreferencesStore.RetryReplacement(_ =>
            opened = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read),
            "Временный файл IGES занят. Повторите выгрузку.");
        using var file = opened!;
        var offsets = new List<long>();
        var header = new List<byte>();
        var row = new byte[80];
        for (int i = 0; i < 1024; i++)
        {
            long offset = file.Position;
            int n = 0;
            while (n < row.Length)
            {
                int read = file.Read(row, n, row.Length - n);
                if (read == 0) throw Invalid();
                n += read;
            }
            if (row[72] == 'D') break;
            if (row[72] == 'G')
            {
                offsets.Add(offset);
                for (int j = 0; j < 72; j++) header.Add(row[j]);
            }
            else if (row[72] != 'S' || offsets.Count != 0) throw Invalid();
            int end = file.ReadByte();
            if (end == '\r') end = file.ReadByte();
            if (end != '\n') throw Invalid();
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
        if (name == start) return;
        int keep = cursor - 1 - name;
        if (keep <= 0) throw Invalid();

        // Preserve field length with blanks inside the string. No subsequent
        // fields, record numbers, byte encodings or geometry need rewriting.
        Buffer.BlockCopy(bytes, name, bytes, start, keep);
        for (int i = keep; i < length; i++) bytes[start + i] = (byte)' ';
        for (int i = start; i < start + length;)
        {
            int count = Math.Min(72 - i % 72, start + length - i);
            file.Position = offsets[i / 72] + i % 72;
            file.Write(bytes, i, count);
            i += count;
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
}
