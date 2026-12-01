using System;
using System.Configuration;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web;

namespace SwiftFinancials.TransportApi
{
    internal sealed class TransportAuthenticationHandler : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Get && request.RequestUri.AbsolutePath.TrimEnd('/').Equals(
                "/api/transport/v1/health", StringComparison.OrdinalIgnoreCase))
                return await base.SendAsync(request, cancellationToken);

            var keyId = Setting("TransportKeyId");
            var secret = Setting("TransportSecret");
            if (string.IsNullOrEmpty(keyId) || string.IsNullOrEmpty(secret))
                return request.CreateResponse(HttpStatusCode.ServiceUnavailable, new { code = "authentication_unavailable" });

            var timestamp = Header(request, "X-Timestamp");
            var signature = Header(request, "X-Signature");
            DateTimeOffset signedAt;
            if (!request.RequestUri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(Header(request, "X-Key-Id"), keyId, StringComparison.Ordinal) ||
                !DateTimeOffset.TryParseExact(timestamp, "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out signedAt) ||
                (DateTimeOffset.UtcNow - signedAt).Duration() > TimeSpan.FromMinutes(5) ||
                signature == null || signature.Length != 64)
                return request.CreateResponse(HttpStatusCode.Unauthorized, new { code = "invalid_signature" });

            var target = HttpContext.Current?.Request.RawUrl ?? request.RequestUri.PathAndQuery;
            var prefix = Encoding.UTF8.GetBytes(timestamp + "\n" + request.Method.Method.ToUpperInvariant() + "\n" + target + "\n");
            var body = request.Content == null ? Array.Empty<byte>() : await request.Content.ReadAsByteArrayAsync();
            using (var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret)))
            {
                hmac.TransformBlock(prefix, 0, prefix.Length, null, 0);
                hmac.TransformFinalBlock(body, 0, body.Length);
                var expected = BitConverter.ToString(hmac.Hash).Replace("-", string.Empty).ToLowerInvariant();
                var difference = 0;
                for (var index = 0; index < expected.Length; index++)
                    difference |= expected[index] ^ signature[index];
                if (difference != 0)
                    return request.CreateResponse(HttpStatusCode.Unauthorized, new { code = "invalid_signature" });
            }

            return await base.SendAsync(request, cancellationToken);
        }

        internal static string Setting(string name) =>
            Environment.GetEnvironmentVariable(name) ?? ConfigurationManager.AppSettings[name];

        private static string Header(HttpRequestMessage request, string name)
        {
            System.Collections.Generic.IEnumerable<string> values;
            if (!request.Headers.TryGetValues(name, out values))
                return null;
            var headers = values.Take(2).ToArray();
            return headers.Length == 1 ? headers[0] : null;
        }
    }
}
