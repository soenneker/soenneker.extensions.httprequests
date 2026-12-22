using Microsoft.AspNetCore.Http;
using System;
using System.Buffers;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Soenneker.Extensions.ValueTask;

namespace Soenneker.Extensions.HttpRequests;

/// <summary>
/// A collection of helpful HttpRequest (from HttpContext) extension methods
/// </summary>
public static class HttpRequestsExtension
{
    /// <summary>
    /// Reads the request body as a UTF-8 string with optional truncation.
    /// </summary>
    /// <param name="request">
    /// The <see cref="HttpRequest"/> whose body should be read.
    /// </param>
    /// <param name="maxBytes">
    /// An optional maximum number of bytes to read from the request body.  
    /// If specified, only up to this many bytes are buffered and returned, and the
    /// string will be annotated with a truncation notice if the actual body length
    /// exceeds the limit. Non-positive values are treated as zero.
    /// If <c>null</c>, the entire body is read (subject to <see cref="int.MaxValue"/>).
    /// </param>
    /// <param name="cancellationToken"></param>
    /// <returns>
    /// A <see cref="string"/> containing the decoded request body if successfully read.  
    /// Returns <c>string.Empty</c> when the body is empty.  
    /// Returns <c>null</c> if the body is non-seekable or too large to buffer safely.
    /// </returns>
    /// <remarks>
    /// The request stream position is reset to its original value after reading.
    /// Callers should ensure <see cref="HttpRequestRewindExtensions.EnableBuffering(HttpRequest)"/> has been invoked
    /// earlier in the pipeline so that the request body stream is seekable.
    /// </remarks>
    public static async ValueTask<string?> ReadBody(this HttpRequest request, int? maxBytes = null, CancellationToken cancellationToken = default)
    {
        long? cl = request.ContentLength;

        if (cl is null or 0)
            return "";

        Stream body = request.Body;
        if (!body.CanSeek)
            return null;

        long length = cl.Value;
        long limit = maxBytes.HasValue ? Math.Min(length, Math.Max(0, maxBytes.Value)) : length;
        if (limit == 0)
            return $" [truncated {length} bytes]";

        if (limit > int.MaxValue)
            return null;

        int toRead = (int)limit;
        long? declaredLength = maxBytes.HasValue ? length : null;
        if (body.GetType() == typeof(MemoryStream))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var memory = (MemoryStream)body;
            if (memory.TryGetBuffer(out ArraySegment<byte> segment))
                return DecodeBody(segment.AsMemory(0, Math.Min(toRead, segment.Count)), declaredLength);

            toRead = Math.Min(toRead, (int)memory.Length);
            if (toRead == 0)
                return string.Empty;
        }

        long originalPos = body.Position;
        body.Position = 0;
        try
        {
            // A complete small body can be decoded on the stack. Truncated results
            // use the memory-backed formatter to write the suffix in the same string.
            if (body.GetType() == typeof(MemoryStream) && (uint)toRead <= 512 &&
                (!declaredLength.HasValue || declaredLength.Value <= toRead))
            {
                Span<byte> bytes = stackalloc byte[toRead];
                int count = body.Read(bytes);
                return Encoding.UTF8.GetString(bytes[..count]);
            }

            byte[] rented = ArrayPool<byte>.Shared.Rent(toRead);
            try
            {
                int read = body.GetType() == typeof(MemoryStream)
                    ? body.Read(rented, 0, toRead)
                    : await body.ReadAtLeastAsync(rented.AsMemory(0, toRead), toRead, throwOnEndOfStream: false,
                        cancellationToken).NoSync();
                return DecodeBody(rented.AsMemory(0, read), declaredLength);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }
        finally
        {
            body.Position = originalPos;
        }
    }

    private static string DecodeBody(ReadOnlyMemory<byte> bytes, long? declaredLength)
    {
        if (bytes.IsEmpty)
            return string.Empty;
        if (declaredLength is not long total || total <= bytes.Length)
            return Encoding.UTF8.GetString(bytes.Span);

        long omitted = total - bytes.Length;
        int chars = Encoding.UTF8.GetCharCount(bytes.Span);
        int written = CountDigits(omitted);
        const string prefix = " [truncated ";
        const string suffix = " bytes]";
        int length = checked(chars + prefix.Length + written + suffix.Length);
        return string.Create(length, (bytes, omitted), static (destination, state) =>
        {
            int offset = Encoding.UTF8.GetChars(state.bytes.Span, destination);
            prefix.AsSpan().CopyTo(destination[offset..]);
            state.omitted.TryFormat(destination[(offset + prefix.Length)..], out _, provider: CultureInfo.InvariantCulture);
            suffix.AsSpan().CopyTo(destination[^suffix.Length..]);
        });
    }

    private static int CountDigits(long value)
    {
        int count = 1;
        while (value >= 10)
        {
            value /= 10;
            count++;
        }

        return count;
    }
}
