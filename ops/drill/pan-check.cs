// O2 drill: reads a restored PAN with the deployment's keys, through the API's own PanProtector (D7).
// A file-based app (.NET 10+): `dotnet run pan-check.cs` builds and runs this one file, no .csproj needed.
//   stdin:  one line "<client code> <pan_enc as hex> <pan_hmac as hex>" (from psql)
//   env:    PAN_ACTIVE_KEY_ID, PAN_KEY_1, PAN_HMAC_KEY (the drill's .env; throwaway keys)
//   stdout: the decrypted PAN and whether the lookup HMAC matches; exit 0 only when both are right.
#:project ../../Api/CaratFlow.Api/CaratFlow.Api.csproj
using CaratFlow.Api.Common.Security;
using Microsoft.Extensions.Options;

var parts = (Console.ReadLine() ?? "").Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
if (parts.Length != 3) { Console.Error.WriteLine("stdin: <client code> <pan_enc hex> <pan_hmac hex>"); return 2; }

var protector = new PanProtector(Options.Create(new PanOptions
{
    ActiveKeyId = int.Parse(Environment.GetEnvironmentVariable("PAN_ACTIVE_KEY_ID") ?? "1"),
    Keys = { ["1"] = Environment.GetEnvironmentVariable("PAN_KEY_1") ?? "" },
    HmacKey = Environment.GetEnvironmentVariable("PAN_HMAC_KEY") ?? "",
}));

var pan = protector.Unprotect(parts[0], Convert.FromHexString(parts[1]));
var hmacOk = protector.Protect(parts[0], pan).Hmac.AsSpan().SequenceEqual(Convert.FromHexString(parts[2]));
Console.WriteLine($"PAN {pan}, lookup HMAC {(hmacOk ? "matches" : "DOES NOT MATCH")}");
return hmacOk ? 0 : 1;
