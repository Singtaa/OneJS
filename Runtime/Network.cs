using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;

namespace OneJS {
    /// <summary>
    /// Provides fetch API functionality for JavaScript.
    /// Wraps UnityWebRequest to provide a Promise-based HTTP client.
    /// </summary>
    public static class Network {
        /// <summary>
        /// Performs an HTTP request. Called from JavaScript via fetch().
        /// Returns JSON string that JS can parse directly.
        /// </summary>
        /// <param name="url">The URL to fetch</param>
        /// <param name="method">HTTP method (GET, POST, PUT, DELETE, etc.)</param>
        /// <param name="body">Request body (for POST/PUT)</param>
        /// <param name="headersJson">JSON object of headers</param>
        /// <returns>JSON string with response data</returns>
        public static async Task<string> FetchAsync(string url, string method, string body, string headersJson) {
            method = method?.ToUpperInvariant() ?? "GET";

            using (var request = CreateRequest(url, method, body)) {
                // Apply headers
                if (!string.IsNullOrEmpty(headersJson)) {
                    ApplyHeaders(request, headersJson);
                }

                // Send request and await completion
                var operation = request.SendWebRequest();
                while (!operation.isDone) {
                    await Task.Yield();
                }

                // Build JSON response
                bool ok = request.result == UnityWebRequest.Result.Success;
                int status = (int)request.responseCode;
                string statusText = GetStatusText(request.responseCode);
                string responseUrl = request.url ?? "";
                string responseBody = request.downloadHandler?.text ?? "";
                var headers = ExtractHeaders(request);
                // No response at all (refused, unreachable, timed out, unreadable):
                // fetch rejects, as on the web. An HTTP error status is a response.
                string error = request.result == UnityWebRequest.Result.ConnectionError ||
                               request.result == UnityWebRequest.Result.DataProcessingError
                    ? request.error ?? request.result.ToString()
                    : null;

                return BuildResponseJson(ok, status, statusText, responseUrl, responseBody, headers, error);
            }
        }

        static string BuildResponseJson(bool ok, int status, string statusText, string url, string body,
            Dictionary<string, string> headers, string error = null) {
            var sb = new StringBuilder();
            sb.Append("{");
            if (error != null) sb.Append($"\"error\":{EscapeJsonString(error)},");
            sb.Append($"\"ok\":{(ok ? "true" : "false")},");
            sb.Append($"\"status\":{status},");
            sb.Append($"\"statusText\":{EscapeJsonString(statusText)},");
            sb.Append($"\"url\":{EscapeJsonString(url)},");
            sb.Append($"\"body\":{EscapeJsonString(body)},");
            sb.Append("\"headers\":{");

            bool first = true;
            foreach (var kvp in headers) {
                if (!first) sb.Append(",");
                sb.Append($"{EscapeJsonString(kvp.Key)}:{EscapeJsonString(kvp.Value)}");
                first = false;
            }

            sb.Append("}}");
            return sb.ToString();
        }

        static string EscapeJsonString(string s) {
            if (s == null) return "null";
            var sb = new StringBuilder();
            sb.Append('"');
            foreach (char c in s) {
                switch (c) {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    default:
                        if (c < 32) {
                            sb.Append($"\\u{(int)c:x4}");
                        } else {
                            sb.Append(c);
                        }
                        break;
                }
            }
            sb.Append('"');
            return sb.ToString();
        }

        static UnityWebRequest CreateRequest(string url, string method, string body) {
            method = string.IsNullOrEmpty(method) ? "GET" : method.ToUpperInvariant();

            switch (method) {
                case "GET":
                    return UnityWebRequest.Get(url);
                case "HEAD":
                    return UnityWebRequest.Head(url);
                default:
                    // Every other method (POST, PUT, PATCH, DELETE, OPTIONS, ...)
                    // goes out as itself, with its body when it has one
                    var request = new UnityWebRequest(url, method) {
                        downloadHandler = new DownloadHandlerBuffer()
                    };
                    if (!string.IsNullOrEmpty(body)) {
                        request.uploadHandler = new UploadHandlerRaw(System.Text.Encoding.UTF8.GetBytes(body));
                    }
                    return request;
            }
        }

        static void ApplyHeaders(UnityWebRequest request, string headersJson) {
            try {
                // Parse simple JSON object { "key": "value", ... }
                // Using a simple parser to avoid external dependencies
                var headers = ParseHeadersJson(headersJson);
                foreach (var kvp in headers) {
                    request.SetRequestHeader(kvp.Key, kvp.Value);
                }
            } catch (Exception ex) {
                // Expected failure: the headers are the script's input, and the
                // request still goes out without them.
                Debug.LogWarning($"[Network] Failed to parse headers: {ex.Message}");
            }
        }

        static Dictionary<string, string> ParseHeadersJson(string json) {
            var result = new Dictionary<string, string>();
            if (string.IsNullOrEmpty(json) || json == "null" || json == "{}") {
                return result;
            }

            // Simple JSON object parser for { "key": "value" } format
            json = json.Trim();
            if (!json.StartsWith("{") || !json.EndsWith("}")) {
                return result;
            }

            json = json.Substring(1, json.Length - 2).Trim();
            if (string.IsNullOrEmpty(json)) {
                return result;
            }

            // Split by comma, handling quoted strings
            int depth = 0;
            int start = 0;
            var pairs = new List<string>();

            for (int i = 0; i < json.Length; i++) {
                char c = json[i];
                if (c == '"') {
                    // Skip to end of string
                    i++;
                    while (i < json.Length && json[i] != '"') {
                        if (json[i] == '\\') i++; // Skip escaped char
                        i++;
                    }
                } else if (c == '{' || c == '[') {
                    depth++;
                } else if (c == '}' || c == ']') {
                    depth--;
                } else if (c == ',' && depth == 0) {
                    pairs.Add(json.Substring(start, i - start).Trim());
                    start = i + 1;
                }
            }
            if (start < json.Length) {
                pairs.Add(json.Substring(start).Trim());
            }

            foreach (var pair in pairs) {
                var colonIdx = pair.IndexOf(':');
                if (colonIdx > 0) {
                    var key = UnquoteString(pair.Substring(0, colonIdx).Trim());
                    var value = UnquoteString(pair.Substring(colonIdx + 1).Trim());
                    if (!string.IsNullOrEmpty(key)) {
                        result[key] = value;
                    }
                }
            }

            return result;
        }

        static string UnquoteString(string s) {
            if (s.Length >= 2 && s.StartsWith("\"") && s.EndsWith("\"")) {
                return s.Substring(1, s.Length - 2)
                    .Replace("\\\"", "\"")
                    .Replace("\\\\", "\\")
                    .Replace("\\n", "\n")
                    .Replace("\\r", "\r")
                    .Replace("\\t", "\t");
            }
            return s;
        }

        static Dictionary<string, string> ExtractHeaders(UnityWebRequest request) {
            var headers = new Dictionary<string, string>();
            var responseHeaders = request.GetResponseHeaders();
            if (responseHeaders != null) {
                foreach (var kvp in responseHeaders) {
                    headers[kvp.Key] = kvp.Value;
                }
            }
            return headers;
        }

        /// <summary>
        /// Load a Texture2D from a URL. Called from JavaScript via loadImageFromUrl().
        /// Uses UnityWebRequestTexture for efficient image downloading and decoding.
        /// </summary>
        /// <param name="url">The image URL to fetch</param>
        /// <returns>Texture2D, or null on failure</returns>
        public static Task<Texture2D> LoadTextureFromUrl(string url) => LoadTextureFromUrl(url, true);

        /// <summary>
        /// The same, saying whether C# may read its pixels back (GetPixels, EncodeToPNG). A readable
        /// texture keeps every pixel in memory beside the GPU's copy, four bytes each and a third more
        /// for mipmaps, so a picture that is only drawn is loaded with `readable` false.
        /// </summary>
        public static async Task<Texture2D> LoadTextureFromUrl(string url, bool readable) {
            using (var request = UnityWebRequestTexture.GetTexture(url, !readable)) {
                var operation = request.SendWebRequest();
                while (!operation.isDone) {
                    await Task.Yield();
                }

                if (request.result != UnityWebRequest.Result.Success) {
                    /*
                     * Two different failures arrive here and Unity's own text does
                     * not separate them. A request that never got the bytes is one
                     * thing; a request that got all of them and could not turn
                     * them into a texture is another, and it reports as
                     * "Data Processing Error, see Download Handler error", which
                     * tells an author nothing about what to change.
                     *
                     * The response code separates them. A 200 with a failed result
                     * means the file is there, it downloaded, and its format is
                     * one Unity does not read. An animated GIF is the common way
                     * in: it uploads, it serves, it returns 200, and it will never
                     * become a texture no matter how many times the path is
                     * checked.
                     */
                    var code = request.responseCode;
                    var size = request.downloadHandler?.data?.Length ?? 0;
                    if (code >= 200 && code < 300) {
                        Debug.LogWarning($"[Network] {url} downloaded {size} bytes and is not an image Unity can decode " +
                            $"(HTTP {code}: {request.error}). It reads PNG and JPEG; GIF, BMP and TIFF it does not. " +
                            "The file is present, so the path is not the problem.");
                    } else {
                        Debug.LogWarning($"[Network] Failed to load texture from {url}: {request.error}");
                    }
                    return null;
                }

                return DownloadHandlerTexture.GetContent(request);
            }
        }

        /// <summary>
        /// Load a font from a URL, as a dynamic SDF font asset a style's
        /// `fontFamily` takes. Called from JavaScript by a game's font loader.
        /// </summary>
        /// <param name="url">The TrueType or OpenType file's URL, or its path in the editor and a desktop player</param>
        /// <returns>FontAsset, or null on failure</returns>
        public static async Task<UnityEngine.TextCore.Text.FontAsset> LoadFontFromUrl(string url) {
            if (!url.Contains("://")) url = new Uri(System.IO.Path.GetFullPath(url)).AbsoluteUri;
            using (var request = UnityWebRequest.Get(url)) {
                var operation = request.SendWebRequest();
                while (!operation.isDone) {
                    await Task.Yield();
                }

                if (request.result != UnityWebRequest.Result.Success) {
                    Debug.LogWarning($"[Network] Failed to load font from {url}: {request.error}");
                    return null;
                }

                var bytes = request.downloadHandler.data;
                var asset = Fonts.FromBytes(bytes, System.IO.Path.GetFileName(url.Split('?', '#')[0]));
                if (asset == null) {
                    // The file is there; it is the format. As with an image, say so,
                    // so the path is not what gets checked.
                    Debug.LogWarning($"[Network] {url} downloaded {bytes.Length} bytes and is not a font Unity can read. " +
                        "It reads TrueType and OpenType (.ttf, .otf); WOFF and WOFF2 it does not. The file is present, so the path is not the problem.");
                }
                return asset;
            }
        }

        static string GetStatusText(long code) {
            switch (code) {
                case 200: return "OK";
                case 201: return "Created";
                case 204: return "No Content";
                case 301: return "Moved Permanently";
                case 302: return "Found";
                case 304: return "Not Modified";
                case 400: return "Bad Request";
                case 401: return "Unauthorized";
                case 403: return "Forbidden";
                case 404: return "Not Found";
                case 405: return "Method Not Allowed";
                case 500: return "Internal Server Error";
                case 502: return "Bad Gateway";
                case 503: return "Service Unavailable";
                default: return "";
            }
        }
    }

}
