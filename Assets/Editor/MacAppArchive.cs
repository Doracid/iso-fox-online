using System;
using System.IO;
using System.IO.Compression;
using System.Text;

internal static class MacAppArchive
{
    private const int DirectoryMode = 0x41ed;  // drwxr-xr-x
    private const int RegularMode = 0x81a4;    // -rw-r--r--
    private const int ExecutableMode = 0x81ed; // -rwxr-xr-x

    internal static void Write(string bundlePath, string archivePath)
    {
        var bundle = new DirectoryInfo(bundlePath);
        if (!bundle.Exists || !bundle.Name.EndsWith(".app", StringComparison.OrdinalIgnoreCase))
            throw new DirectoryNotFoundException($"缺少 macOS 应用目录：{bundlePath}");

        string temporary = archivePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite))
            {
                using (var archive = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
                    AddDirectory(archive, bundle, bundle.Name);
                MarkUnixCreator(file);
            }
            if (File.Exists(archivePath))
                File.Replace(temporary, archivePath, null);
            else
                File.Move(temporary, archivePath);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    private static void AddDirectory(ZipArchive archive, DirectoryInfo folder, string path)
    {
        CheckForLink(folder);
        archive.CreateEntry(path + "/").ExternalAttributes = (DirectoryMode << 16) | 0x10;
        foreach (FileInfo file in folder.EnumerateFiles())
        {
            CheckForLink(file);
            string entryPath = path + "/" + file.Name;
            var entry = archive.CreateEntryFromFile(file.FullName, entryPath, CompressionLevel.Optimal);
            int mode = entryPath.IndexOf("/Contents/MacOS/", StringComparison.Ordinal) >= 0 ? ExecutableMode : RegularMode;
            entry.ExternalAttributes = mode << 16;
        }
        foreach (DirectoryInfo child in folder.EnumerateDirectories())
            AddDirectory(archive, child, path + "/" + child.Name);
    }

    private static void CheckForLink(FileSystemInfo item)
    {
        if ((item.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"应用内包含链接，请在 macOS 上用 Finder 压缩整个应用：{item.Name}");
    }

    private static void MarkUnixCreator(FileStream file)
    {
        // The ZIP writer uses the Windows creator ID. macOS needs the Unix ID to read the POSIX mode bits.
        using var reader = new BinaryReader(file, Encoding.UTF8, leaveOpen: true);
        long end = file.Length - 22; // ZipArchive writes no archive comment here.
        file.Position = end;
        if (reader.ReadUInt32() != 0x06054b50)
            throw new InvalidDataException("无法读取 macOS ZIP 的目录记录。");
        file.Position = end + 16;
        long centralDirectory = reader.ReadUInt32();
        if (centralDirectory == uint.MaxValue)
        {
            file.Position = end - 20;
            if (reader.ReadUInt32() != 0x07064b50)
                throw new InvalidDataException("无法读取 macOS ZIP64 的目录记录。");
            file.Position += 4;
            long zip64End = reader.ReadInt64();
            file.Position = zip64End + 48;
            centralDirectory = reader.ReadInt64();
        }

        file.Position = centralDirectory;
        while (reader.ReadUInt32() == 0x02014b50)
        {
            long entryStart = file.Position - 4;
            file.Position = entryStart + 5;
            file.WriteByte(3); // Version made by: Unix.
            file.Position = entryStart + 28;
            int nameLength = reader.ReadUInt16();
            int extraLength = reader.ReadUInt16();
            int commentLength = reader.ReadUInt16();
            file.Position = entryStart + 46 + nameLength + extraLength + commentLength;
        }
    }
}
