using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;

// Use the exact tested synthetic fixture generator. Run this outside the
// consumer process to keep the uncompressed preparation arrays out of its HWM.
string directory = Path.GetFullPath(args[0]);
AssemblyLoadContext.Default.Resolving += (context, name) =>
{
    string path = Path.Combine(directory, name.Name + ".dll");
    return File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
};
var assembly = Assembly.LoadFrom(Path.Combine(directory, "System.Text.Xml.IntegrationBenchmarks.dll"));
var fixture = assembly.GetType("System.Text.Xml.IntegrationBenchmarks.ZstdFixture", throwOnError: true)!;
var prepare = fixture.GetMethod("Prepare", BindingFlags.NonPublic | BindingFlags.Static)!;
object prepared = prepare.Invoke(null, [int.Parse(args[1]), args[2]])!;
byte[] bytes = (byte[])prepared.GetType().GetField("Item2")!.GetValue(prepared)!;
Console.WriteLine($"{bytes.Length},{Convert.ToHexString(SHA256.HashData(bytes))}");
