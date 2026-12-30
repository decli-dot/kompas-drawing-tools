using System;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Threading;
using System.Windows.Forms;
using KompasDrawingTools;

internal static partial class Program
{
    private static void CheckLocalUpdates(string folder)
    {
        var asm = typeof(ReleaseUpdates).Assembly;
        Check(!asm.GetManifestResourceNames().Any(n => n.EndsWith("UpdateChannel.txt")) &&
            ReleaseUpdates.ReleasesUrl == "https://github.com/decli-dot/kompas-drawing-tools/releases",
            "Unexpected update channel");
        var file = Path.Combine(folder, ReleaseUpdates.FileName);
        File.Copy(asm.Location, file);
        byte[] original = File.ReadAllBytes(file);
        using var sha = SHA256.Create();
        string digest = BitConverter.ToString(sha.ComputeHash(original)).Replace("-", "");
        Version inspect() => ReleaseUpdates.ReadVersionAsync(folder, CancellationToken.None).GetAwaiter().GetResult();
        Version verify(Version v, string expected) =>
            ReleaseUpdates.VerifyLocalAsync(folder, v, expected, CancellationToken.None).GetAwaiter().GetResult();
        Reject(() => ReleaseUpdates.ReadVersionAsync("relative", CancellationToken.None).GetAwaiter().GetResult());
        var v = inspect();
        Check(v == ReleaseUpdates.Installed && verify(v, digest.ToLowerInvariant()) == v,
            "Installed version or expected digest changed");
        using (var dialog = new ReleaseDigestDialog(folder, v))
        {
            var input = Descendants(dialog).OfType<TextBox>().Single(t => !t.ReadOnly);
            var submit = (Button)dialog.AcceptButton;
            Check(!submit.Enabled, "Missing SHA-256 accepted");
            input.Text = "X" + digest.Substring(1);
            Check(!submit.Enabled, "Non-hexadecimal SHA-256 accepted");
            input.Text = " " + digest.ToLowerInvariant() + " ";
            Check(submit.Enabled && dialog.Digest == digest.ToLowerInvariant(), "Valid SHA-256 rejected");
        }
        Reject(() => verify(v, digest.Substring(1)));
        Reject(() => verify(v, "z" + digest.Substring(1)));
        void Invalid(Action test)
        {
            try { test(); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("Accepted an unexpected local update");
        }

        Invalid(() => verify(new Version(v.Major + 1, 0, 0, 0), digest));
        byte[] altered = (byte[])original.Clone();
        altered[altered.Length - 1] ^= 1;
        File.WriteAllBytes(file, altered);
        Invalid(() => verify(v, digest));
        Check(File.ReadAllBytes(file).SequenceEqual(altered), "Checker wrote to the candidate file");
        File.Copy(typeof(Program).Assembly.Location, file, true);
        Invalid(() => inspect());
        File.Delete(file);
        try { inspect(); throw new InvalidOperationException("Missing update accepted"); }
        catch (FileNotFoundException) { }

        using var blocked = new ManualResetEventSlim();
        using var done = new ManualResetEventSlim();
        try
        {
            var late = ReleaseUpdates.ReadWithDeadline(() =>
            {
                blocked.Wait(5000);
                done.Set();
                return new Version(99, 0);
            }, CancellationToken.None, 40);
            try { late.GetAwaiter().GetResult(); throw new InvalidOperationException("Deadline ignored"); }
            catch (TimeoutException) { }
            var retry = ReleaseUpdates.ReadWithDeadline(() => v, CancellationToken.None).GetAwaiter().GetResult();
            Check(retry == v, "Cannot retry while waiting for a late folder");
        }
        finally { blocked.Set(); }
        Check(done.Wait(5000), "Background read did not finish");
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        try
        {
            ReleaseUpdates.ReadVersionAsync(folder, cancel.Token).GetAwaiter().GetResult();
            throw new InvalidOperationException("Cancellation ignored");
        }
        catch (OperationCanceledException) { }
        Console.WriteLine("PASS: manual release channel, local version, digest, file checks, timeout, retry and cancellation.");
    }

    private static void CheckPasswordChange(string dir)
    {
        string path = Path.Combine(dir, "legacy-credentials.json");
        var store = new CatalogStore(path);
        string oldPassword = Guid.NewGuid().ToString("N").Substring(0, 8);
        string newPassword = Guid.NewGuid().ToString("N");
        var old = new CatalogData
        {
            Salt = new byte[24], Revision = Guid.NewGuid().ToString("N"), UpdateFolder = dir,
            Developers = { "Тестовый" }
        };
        using (var random = RandomNumberGenerator.Create()) random.GetBytes(old.Salt);
        using (var kdf = new Rfc2898DeriveBytes(oldPassword, old.Salt, 310_000, HashAlgorithmName.SHA256))
            old.Verifier = kdf.GetBytes(32);
        using (var output = File.Create(path))
            new DataContractJsonSerializer(typeof(CatalogData)).WriteObject(output, old);

        byte[] snapshot = File.ReadAllBytes(path);
        using var session = CatalogStore.Session.Open(store, oldPassword);
        using var stale = CatalogStore.Session.Open(store, oldPassword);
        Reject(() => CatalogStore.Session.ValidateNewPassword(oldPassword));
        Reject(() => CatalogStore.Session.ValidateNewPassword(new string(' ', 20)));
        Reject(() => session.ChangePassword("wrong", newPassword));
        Check(snapshot.SequenceEqual(File.ReadAllBytes(path)), "Legacy login or failure changed the catalog");
        stale.SetUpdateFolder(dir);
        session.Reload();
        Check(session.Data.Revision == stale.Data.Revision, "Draft cannot refresh after concurrent edit");
        session.ChangePassword(oldPassword, newPassword);
        Check(session.Data.PasswordIterations == 600_000 && !session.Data.Salt.SequenceEqual(old.Salt),
            "Password policy not upgraded");
        Reject(() => stale.Reload());
        Reject(() => stale.SetUpdateFolder(null));
        Reject(() => session.VerifyPassword(oldPassword));
        session.VerifyPassword(newPassword);
        using (var reader = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var release = new Thread(() => { Thread.Sleep(55); reader.Dispose(); });
            release.Start();
            try { session.SetUpdateFolder(dir); }
            finally { release.Join(); }
        }
        Reject(() => CatalogStore.Session.Open(store, oldPassword));
        using var reopened = CatalogStore.Session.Open(store, newPassword);
        Check(reopened.Data.UpdateFolder == dir && reopened.Data.Developers.SequenceEqual(old.Developers) &&
            !File.ReadAllText(path).Contains(newPassword), "Credential rotation changed data or retained plaintext");
        Console.WriteLine("PASS: legacy credentials, draft refresh, password rotation, idle unlock and stale-session protection.");
    }
}
