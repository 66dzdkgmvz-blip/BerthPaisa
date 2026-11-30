// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
// Publisher-side release tool. Never shipped with the app.
//   keygen <private-key-path>                   create a P-256 release-signing key (PKCS#8) and print its public key
//   sign <private-key-path> <key-id> <package> <version> <package-url> [notes] [minimum-version]
//                                               print a signed update envelope for the package
using System.Security.Cryptography;
using BerthPaisa.Infrastructure.Updates;

return args.FirstOrDefault() switch
{
    "keygen" when args.Length == 2 => KeyGen(args[1]),
    "sign" when args.Length >= 6 => Sign(args),
    _ => Usage(),
};

static int Usage()
{
    Console.Error.WriteLine("usage: keygen <private-key-path> | sign <private-key-path> <key-id> <package> <version> <package-url> [notes] [minimum-version]");
    return 2;
}

static int KeyGen(string path)
{
    if (File.Exists(path)) { Console.Error.WriteLine("Refusing to overwrite an existing key."); return 1; }
    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
    using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    File.WriteAllBytes(path, key.ExportPkcs8PrivateKey());
    Console.WriteLine(Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()));
    return 0;
}

static int Sign(string[] a)
{
    var package = new FileInfo(a[3]);
    if (!package.Exists) { Console.Error.WriteLine("Package not found."); return 1; }
    string sha;
    using (var fs = package.OpenRead()) sha = Convert.ToHexString(SHA256.HashData(fs));
    var m = new UpdateManifest("BerthPaisa", a[4], DateTimeOffset.UtcNow, a[5], sha, package.Length, package.Name, a.ElementAtOrDefault(7), a.ElementAtOrDefault(6));
    Console.WriteLine(UpdateVerifier.Sign(m, a[2], File.ReadAllBytes(a[1])));
    return 0;
}
