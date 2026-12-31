using System.Reflection;
using System.Text;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Json.Tests;

[TestFixture]
public sealed class ByteStoreResetZeroingTests
{
    [Test]
    public void ByteStore_Reset_And_RemovePrefix_Zero_Residual_Bytes()
    {
        Type? storeType = typeof(XmlJsonTranscoder).Assembly.GetType("CoreXml.Json.ByteStore");
        storeType.ShouldNotBeNull();

        using var store = (IDisposable)Activator.CreateInstance(
            storeType,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null,
            args: [4096, null],
            culture: null)!;

        MethodInfo removePrefix = storeType.GetMethod("RemovePrefix", BindingFlags.Instance | BindingFlags.NonPublic)!;
        MethodInfo reset = storeType.GetMethod("Reset", BindingFlags.Instance | BindingFlags.NonPublic)!;
        FieldInfo bytesField = storeType.GetField("_bytes", BindingFlags.Instance | BindingFlags.NonPublic)!;
        PropertyInfo lengthProp = storeType.GetProperty("Length", BindingFlags.Instance | BindingFlags.NonPublic)!;

        byte[] secret = Encoding.UTF8.GetBytes("FHIR-PATIENT-SECRET-MRN-1234567890");
        WriteBytes(store, secret);

        byte[] backing = (byte[])bytesField.GetValue(store)!;
        backing.Length.ShouldBeLessThanOrEqualTo(4096);

        // Partial RemovePrefix must zero vacated tail bytes.
        removePrefix.Invoke(store, [12]);
        int remaining = (int)lengthProp.GetValue(store)!;
        remaining.ShouldBe(secret.Length - 12);
        for (int i = remaining; i < secret.Length; i++)
            backing[i].ShouldBe((byte)0, $"Expected vacated tail byte {i} to be zeroed by RemovePrefix.");

        // Reset on <= 4096 buffer must zero retained bytes.
        reset.Invoke(store, null);
        ((int)lengthProp.GetValue(store)!).ShouldBe(0);
        for (int i = 0; i < secret.Length; i++)
            backing[i].ShouldBe((byte)0, $"Expected retained byte {i} to be zeroed by Reset().");
        // Verify full RemovePrefix zeros all retained bytes too.
        WriteBytes(store, secret);
        backing = (byte[])bytesField.GetValue(store)!;
        removePrefix.Invoke(store, [secret.Length]);
        ((int)lengthProp.GetValue(store)!).ShouldBe(0);
        for (int i = 0; i < secret.Length; i++)
            backing[i].ShouldBe((byte)0, $"Expected byte {i} to be zeroed by full RemovePrefix.");
    }

    [Test]
    public void ByteStore_GetSpan_CapsExposedSlice_ToRequestedSizeHint()
    {
        Type? storeType = typeof(XmlJsonTranscoder).Assembly.GetType("CoreXml.Json.ByteStore");
        storeType.ShouldNotBeNull();

        using var store = (IDisposable)Activator.CreateInstance(
            storeType,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null,
            args: [4096, null],
            culture: null)!;

        MethodInfo getMemory = storeType.GetMethod("GetMemory", BindingFlags.Instance | BindingFlags.Public)!;
        MethodInfo advance = storeType.GetMethod("Advance", BindingFlags.Instance | BindingFlags.Public)!;
        MethodInfo reset = storeType.GetMethod("Reset", BindingFlags.Instance | BindingFlags.NonPublic)!;
        FieldInfo bytesField = storeType.GetField("_bytes", BindingFlags.Instance | BindingFlags.NonPublic)!;

        // Grow backing buffer to >= 2048 then reset.
        var big = (Memory<byte>)getMemory.Invoke(store, [2048])!;
        big.Length.ShouldBe(2048);
        advance.Invoke(store, [2048]);
        reset.Invoke(store, null);

        // Request a small slice (24 bytes) and place a sentinel outside it.
        var small = (Memory<byte>)getMemory.Invoke(store, [24])!;
        small.Length.ShouldBe(24);
        "SECRET-JSON-TOKEN-123456"u8.CopyTo(small.Span);
        advance.Invoke(store, [24]);

        byte[] backing = (byte[])bytesField.GetValue(store)!;
        backing[1024] = 0x5A;

        reset.Invoke(store, null);
        for (int i = 0; i < 24; i++)
            backing[i].ShouldBe((byte)0, $"Expected exposed ByteStore byte {i} to be zeroed after Reset().");
        backing[1024].ShouldBe((byte)0x5A);

        // Default sizeHint=0 exposes a bounded 512-byte slice rather than the full backing buffer.
        var defaultMem = (Memory<byte>)getMemory.Invoke(store, [0])!;
        defaultMem.Length.ShouldBe(512);
        reset.Invoke(store, null);
    }

    private static void WriteBytes(object target, byte[] data)
    {
        // Use GetSpan/Advance since reflection cannot box ReadOnlySpan<byte>.
        MethodInfo getSpan = target.GetType().GetMethod("GetMemory", BindingFlags.Instance | BindingFlags.Public)!;
        MethodInfo advance = target.GetType().GetMethod("Advance", BindingFlags.Instance | BindingFlags.Public)!;
        var mem = (Memory<byte>)getSpan.Invoke(target, [data.Length])!;
        data.CopyTo(mem.Span);
        advance.Invoke(target, [data.Length]);
    }
}
