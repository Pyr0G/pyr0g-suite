using System.Text.Json;
using Hub.Core;
using Hub.CatalogTool;
using Hub.Install;

try
{
    const string publicKey = "config/catalog.pub";
    switch (args)
    {
        case ["validate", var folder]:
        {
            var definitions = CatalogTrust.LoadFolder(folder);
            Refresh.Validate(definitions, definitions);
            Console.WriteLine($"{definitions.Tools.Length} definitions validated.");
            break;
        }
        case ["self-test", var folder]:
            Checks.Run(CatalogTrust.LoadFolder(folder));
            break;
        case ["refresh", _, _, ..] when args.Length <= 4:
        case ["check", _]:
        {
            using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            {
                MaxResponseContentBufferSize = 4 * 1024 * 1024,
                Timeout = TimeSpan.FromSeconds(45)
            };
            client.DefaultRequestHeaders.UserAgent.Add(PackageFile.UserAgent("-Catalog"));
            var definitions = CatalogTrust.LoadFolder(args[1]);
            if (args[0] == "check")
            {
                var feeds = new Feeds(client);
                foreach (var tool in definitions.Tools.Where(t => t.Feed != null))
                {
                    var item = await feeds.ResolveAsync(tool, CancellationToken.None);
                    Console.WriteLine($"{tool.Id}  {item.Version}  {item.Url}");
                }
                Console.WriteLine("Metadata check complete. No packages downloaded or candidate written.");
                break;
            }
            var previous = args.Length == 3 ? null :
                CatalogTrust.Verify(File.ReadAllText(args[3]), File.ReadAllText(publicKey));
            var candidate = await new Refresh(client).RunAsync(definitions, previous);
            AtomicFile.Write(args[2], JsonSerializer.Serialize(candidate, HubJson.Options));
            Console.WriteLine($"Prepared {candidate.Tools.Length} entries, revision {candidate.Revision}.");
            break;
        }
        case ["sign", var input, var destination]:
        {
            var candidate = JsonSerializer.Deserialize<Catalog>(File.ReadAllBytes(input), HubJson.Options)
                ?? throw new InvalidDataException("Empty candidate.");
            Refresh.Validate(CatalogTrust.LoadFolder("catalog"), candidate);
            if (candidate.Revision <= 0 || candidate.Revision > DateTimeOffset.UtcNow.ToUnixTimeSeconds())
                throw new InvalidDataException("Invalid revision.");
            var key = Environment.GetEnvironmentVariable("CATALOG_PRIVATE_KEY");
            if (string.IsNullOrWhiteSpace(key))
                throw new InvalidOperationException("Set CATALOG_PRIVATE_KEY to a PKCS#8 private key in PEM format.");
            string envelope = CatalogTrust.Sign(candidate, key);
            _ = CatalogTrust.Verify(envelope, File.ReadAllText(publicKey));
            AtomicFile.Write(destination, envelope);
            Console.WriteLine($"Verified signed revision {candidate.Revision} against {publicKey}.");
            break;
        }
        default:
            throw new ArgumentException("Expected validate <folder>, self-test <folder>, check <folder>, " +
                "refresh <folder> <output> [previous-signed-catalog] or sign <candidate> <output>.");
    }
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}
