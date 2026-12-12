using Microsoft.AspNetCore.Http;
using System;
using System.Buffers;
using System.Globalization;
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

        if (!request.Body.CanSeek)
            return null;

        long originalPos = request.Body.Position;
        request.Body.Position = 0;

        try
        {
            long toReadLong = maxBytes.HasValue ? Math.Min(cl.Value, Math.Max(0, maxBytes.Value)) : cl.Value;

            if (toReadLong == 0)
                return $" [truncated {cl.Value} bytes]";

            if (toReadLong > int.MaxValue)
                return null; // too large to buffer

            var toRead = (int)toReadLong;

            byte[] rented = ArrayPool<byte>.Shared.Rent(toRead);

            try
            {
                var readTotal = 0;
                while (readTotal < toRead)
                {
                    int read = await request.Body.ReadAsync(rented.AsMemory(readTotal, toRead - readTotal), cancellationToken).NoSync();

                    if (read == 0) 
                        break;
                    readTotal += read;
                }

                if (readTotal == 0)
                    return "";

                if (!maxBytes.HasValue || cl.Value <= readTotal)
                    return Encoding.UTF8.GetString(rented, 0, readTotal);

                long omitted = cl.Value - readTotal;
                int chars = Encoding.UTF8.GetCharCount(rented, 0, readTotal);
                Span<char> digits = stackalloc char[20];
                omitted.TryFormat(digits, out int written, provider: CultureInfo.InvariantCulture);
                const string prefix = " [truncated ";
                const string suffix = " bytes]";
                int length = checked(chars + prefix.Length + written + suffix.Length);
                return string.Create(length, (rented, readTotal, omitted), static (destination, state) =>
                {
                    int offset = Encoding.UTF8.GetChars(state.rented.AsSpan(0, state.readTotal), destination);
                    prefix.AsSpan().CopyTo(destination[offset..]);
                    state.omitted.TryFormat(destination[(offset + prefix.Length)..], out _, provider: CultureInfo.InvariantCulture);
                    suffix.AsSpan().CopyTo(destination[^suffix.Length..]);
                });
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }
        finally
        {
            request.Body.Position = originalPos;
        }
    }
}
