// Copyright (c) Royal Apps. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for details.
// Extracted from RoyalTerminal.Terminal/Terminal/SshCredentialProviders.cs (atomic file I/O helper only;
// DPAPI credential storage is omitted because Roda never stores SSH passwords, card 1810C).

using System.Text;

namespace RoyalTerminal.Terminal;

internal static class SshSecretFileIo
{
    private static readonly UTF8Encoding s_utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private const UnixFileMode OwnerReadWriteMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode OwnerDirectoryMode =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    public static void WriteJsonAtomically(string filePath, string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(json);

        string? directory = Path.GetDirectoryName(filePath);
        string baseDirectory = string.IsNullOrWhiteSpace(directory)
            ? Directory.GetCurrentDirectory()
            : directory;
        CreateSecureDirectory(baseDirectory);

        string tempPath = Path.Combine(baseDirectory, $"{Path.GetFileName(filePath)}.{Guid.NewGuid():N}.tmp");

        try
        {
            using (FileStream stream = OpenSecureCreateStream(tempPath))
            {
                using StreamWriter writer = new(stream, s_utf8NoBom);
                writer.Write(json);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            RestrictFilePermissionsIfSupported(tempPath);
            File.Move(tempPath, filePath, overwrite: true);
            RestrictFilePermissionsIfSupported(filePath);
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // Best effort cleanup only.
            }
        }
    }

    public static void WriteBytesAtomically(string filePath, ReadOnlySpan<byte> payload)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        string? directory = Path.GetDirectoryName(filePath);
        string baseDirectory = string.IsNullOrWhiteSpace(directory)
            ? Directory.GetCurrentDirectory()
            : directory;
        CreateSecureDirectory(baseDirectory);

        string tempPath = Path.Combine(baseDirectory, $"{Path.GetFileName(filePath)}.{Guid.NewGuid():N}.tmp");

        try
        {
            using (FileStream stream = OpenSecureCreateStream(tempPath))
            {
                stream.Write(payload);
                stream.Flush(flushToDisk: true);
            }

            RestrictFilePermissionsIfSupported(tempPath);
            File.Move(tempPath, filePath, overwrite: true);
            RestrictFilePermissionsIfSupported(filePath);
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // Best effort cleanup only.
            }
        }
    }

    private static FileStream OpenSecureCreateStream(string path)
    {
        FileStreamOptions options = new()
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            Options = FileOptions.WriteThrough,
        };

        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = OwnerReadWriteMode;
        }

        return new FileStream(path, options);
    }

    private static void RestrictFilePermissionsIfSupported(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            File.SetUnixFileMode(path, OwnerReadWriteMode);
        }
        catch
        {
            // Best effort only.
        }
    }

    private static void CreateSecureDirectory(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path);
            return;
        }

        bool alreadyExists = Directory.Exists(path);
        DirectoryInfo directory = Directory.CreateDirectory(path, OwnerDirectoryMode);
        if (alreadyExists)
        {
            return;
        }

        try
        {
            File.SetUnixFileMode(directory.FullName, OwnerDirectoryMode);
        }
        catch
        {
            // Best effort only.
        }
    }
}
