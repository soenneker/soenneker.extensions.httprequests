using Microsoft.AspNetCore.Http;
using System.IO;
using System.Text;
using System.Threading;
using Soenneker.Tests.Unit;

namespace Soenneker.Extensions.HttpRequests.Tests;

public sealed class HttpRequestsExtensionTests : UnitTest
{
    [Test]
    public async System.Threading.Tasks.ValueTask Non_positive_limit_returns_a_zero_byte_preview(CancellationToken cancellationToken)
    {
        byte[] body = Encoding.UTF8.GetBytes("hello");
        var context = new DefaultHttpContext();
        context.Request.ContentLength = body.Length;
        context.Request.Body = new MemoryStream(body);

        await Assert.That(await context.Request.ReadBody(-1, cancellationToken)).IsEqualTo(" [truncated 5 bytes]");
    }

    [Test]
    public async System.Threading.Tasks.ValueTask Truncation_counts_bytes_and_restores_the_stream_position(CancellationToken cancellationToken)
    {
        byte[] bytes = Encoding.UTF8.GetBytes("a€bc");
        var request = new DefaultHttpContext().Request;
        request.ContentLength = bytes.Length;
        request.Body = new MemoryStream(bytes) { Position = 1 };

        await Assert.That(await request.ReadBody(4, cancellationToken)).IsEqualTo("a€ [truncated 2 bytes]");
        await Assert.That(await request.ReadBody(2, cancellationToken)).IsEqualTo("a� [truncated 4 bytes]");
        await Assert.That(request.Body.Position).IsEqualTo(1L);
    }

    [Test]
    public async System.Threading.Tasks.Task Hidden_memory_body_uses_available_bytes_and_restores_position()
    {
        var request = new DefaultHttpContext().Request;
        using var body = new MemoryStream(Encoding.UTF8.GetBytes("abc")) { Position = 2 };
        request.Body = body;
        foreach (int omitted in new[] { 1, 9, 10, 99, 100, 999, 1000, 1000000 })
        {
            request.ContentLength = 3 + omitted;
            await Assert.That(await request.ReadBody(int.MaxValue)).IsEqualTo($"abc [truncated {omitted} bytes]");
            await Assert.That(body.Position).IsEqualTo(2L);
        }
    }
}
