// Copyright (c) 2026 Neil Colvin. See LICENSE.
using System.Security.Cryptography;
using TouchpanelDirect.Setup;

internal static class RecordTests
{
    internal static void Run()
    {
        var temp = Directory.CreateTempSubdirectory("TpdTest");
        string path = Path.Combine(temp.FullName, "site", "run", "record" + LocalRecords.Extension);
        byte[] key = RandomNumberGenerator.GetBytes(32);
        byte[] text = "synthetic recovery record"u8.ToArray();
        try
        {
            var bytes = LocalRecords.Seal(path, text, key);
            void Require(bool ok)
            {
                if (!ok) throw new InvalidDataException("Unexpected record result");
            }
            void Reject(string name, byte[] data, byte[] testKey)
            {
                try { LocalRecords.Open(name, data, testKey); }
                catch (CryptographicException) { return; }
                throw new InvalidDataException("Damaged or misplaced record accepted");
            }
            Require(LocalRecords.Open(path, bytes, key).SequenceEqual(text));
            Require(!bytes.SequenceEqual(LocalRecords.Seal(path, text, key)));
            Reject(path, bytes, RandomNumberGenerator.GetBytes(32));
            Reject(path + ".copy", bytes, key);
            Reject(path.Replace("site", "other"), bytes, key);
            Reject(path, bytes[..5], key);
            foreach (int index in new[] { 0, 4, 16, bytes.Length - 1 })
            {
                var bad = bytes.ToArray();
                bad[index] ^= 1;
                Reject(path, bad, key);
            }
            if (OperatingSystem.IsWindows())
            {
                var legacy = ProtectedData.Protect(text, null, DataProtectionScope.CurrentUser);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, legacy);
                Require(LocalRecords.Read(path).SequenceEqual(text));
                File.Delete(path);
                LocalRecords.Save(path, text.ToArray());
                Require(ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser).SequenceEqual(text));
                bool refused = false;
                try { LocalRecords.Save(path, text.ToArray()); }
                catch (IOException) { refused = true; }
                Require(refused && LocalRecords.Read(path).SequenceEqual(text));
            }
            Console.WriteLine("PASS sealed record integrity, context, wrong key, truncation and platform recovery checks");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            temp.Delete(true);
        }
    }
}