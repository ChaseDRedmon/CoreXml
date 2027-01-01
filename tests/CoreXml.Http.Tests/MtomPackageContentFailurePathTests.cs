using System.Text;
using CoreXml.Http;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Http.Tests;

[TestFixture]
public sealed class MtomPackageContentFailurePathTests
{
    [Test]
    public async Task SerializeToStreamAsync_CallbackOpensRootWithoutDisposingAndThrows_AbortsWriterWithoutClosingBoundary()
    {
        const string boundary = "http-1524-abort-async";
        Stream? openedRoot = null;
        var content = new MtomPackageContent(
            async (pkg, ct) =>
            {
                openedRoot = await pkg.OpenRootXmlStreamAsync(ct);
                await openedRoot.WriteAsync("<partial/>"u8.ToArray(), ct);
                throw new InvalidOperationException("boom in callback");
            },
            boundary: boundary);

        using var output = new MemoryStream();
        await Should.ThrowAsync<InvalidOperationException>(async () => await content.CopyToAsync(output));

        openedRoot.ShouldNotBeNull();
        Should.Throw<ObjectDisposedException>(() => openedRoot!.WriteByte((byte)'X'));
        Encoding.ASCII.GetString(output.ToArray()).ShouldNotContain($"--{boundary}--");
    }

    [Test]
    public void SerializeToStream_CallbackOpensRootWithoutDisposingAndThrows_AbortsWriterWithoutClosingBoundary()
    {
        const string boundary = "http-1524-abort-sync";
        Stream? openedRoot = null;
        var content = new MtomPackageContent(
            pkg =>
            {
                openedRoot = pkg.OpenRootXmlStream();
                openedRoot.Write("<partial/>"u8);
                throw new InvalidOperationException("boom in sync callback");
            },
            boundary: boundary);

        using var output = new MemoryStream();
        Should.Throw<InvalidOperationException>(() => content.CopyTo(output, context: null, CancellationToken.None));

        openedRoot.ShouldNotBeNull();
        Should.Throw<ObjectDisposedException>(() => openedRoot!.WriteByte((byte)'X'));
        Encoding.ASCII.GetString(output.ToArray()).ShouldNotContain($"--{boundary}--");
    }
}
