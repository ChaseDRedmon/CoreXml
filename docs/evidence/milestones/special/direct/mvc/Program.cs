using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.AspNetCore;
using Microsoft.AspNetCore.Mvc;

[MethodImpl(MethodImplOptions.NoInlining)]
static WeakReference Collectible()
{
    var asm=AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("Model"),AssemblyBuilderAccess.RunAndCollect);
    var type=asm.DefineDynamicModule("Main").DefineType("TestDto",TypeAttributes.Public).CreateType()!;
    var list=typeof(List<>).MakeGenericType(type);
    var inspect=typeof(SystemTextXmlInputFormatter).Assembly.GetType("System.Text.Xml.AspNetCore.SystemTextXmlValidation")!
       .GetMethod("InspectCollection",BindingFlags.Static|BindingFlags.NonPublic)!;
    object?[] call=[list,null];
    if(inspect.Invoke(null,call)!.ToString()!="Supported" || !ReferenceEquals(call[1],type))throw new Exception("inspection");
    return new WeakReference(type);
}
Console.WriteLine(Environment.Version);
var policy=XmlNamingPolicy.SnakeCaseLower;
string key=string.Concat(Enumerable.Repeat("abCDxy",682));
_ = policy.ConvertName("Id");
for(int i=0;i<2;i++){
 long b=GC.GetAllocatedBytesForCurrentThread();
 string r=policy.ConvertName(key);
 long count=GC.GetAllocatedBytesForCurrentThread()-b;
 if(r!=System.Text.Json.JsonNamingPolicy.SnakeCaseLower.ConvertName(key))throw new Exception("unexpected name");
 Console.WriteLine($"name {i} {count}");
}
WeakReference collectible=Collectible();
for(int j=0;j<10 && collectible.IsAlive;j++){ GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); }
Console.WriteLine("type.retained="+collectible.IsAlive);
if(collectible.IsAlive)throw new Exception("collectible model survived");
var builder=WebApplication.CreateBuilder();
builder.Logging.ClearProviders();
builder.WebHost.ConfigureKestrel(k=>k.Listen(IPAddress.Loopback,0));
builder.Services.AddControllers().AddSystemTextXmlFormatters();
await using var host=builder.Build();
host.MapControllers();
await host.StartAsync();
using var c=new HttpClient(new SocketsHttpHandler{UseProxy=false}){BaseAddress=new Uri(host.Urls.Single())};
c.DefaultRequestHeaders.Accept.ParseAdd("application/xml");
const string wire="<Many><Id>173</Id></Many>";
async Task Round()
{
 using var body=new StringContent(wire,Encoding.UTF8,"application/xml");
 using var response=await c.PostAsync("/test",body);
 var result=await response.Content.ReadAsStringAsync();
 if(!response.IsSuccessStatusCode||result!=wire)throw new Exception(response.StatusCode+": "+result);
}
for(int i=0;i<100;i++)await Round();
for(int j=0;j<7;j++) {
 long b=GC.GetTotalAllocatedBytes(true),start=Stopwatch.GetTimestamp();
 for(int i=0;i<500;i++)await Round();
 double us=Stopwatch.GetElapsedTime(start).TotalMicroseconds/500;
 long bytes=GC.GetTotalAllocatedBytes(true)-b;
 Console.WriteLine($"http {j} {us:F2} {bytes/500.0:F1}");
}
await host.StopAsync();
public interface I<T>{}
public sealed class Many:I<int>,I<long>,I<short>,I<decimal>,I<byte>,I<float>,I<Guid>,I<char>{public int Id{get;set;}}
[ApiController]
public sealed class CheckController:ControllerBase {
 [HttpPost("/test")]public Many Post([FromBody] Many x)=>x;
}
