using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using KH.Revit.Commands;
using KH.Revit.Util;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace KH.Revit.Bridge
{
    /// <summary>
    /// Local HTTP endpoint the MCP server talks to.
    ///
    ///   POST http://localhost:{port}/call   header X-KH-Token: {token}
    ///   body {"command": "takeoff", "args": {...}}
    ///   →    {"ok": true, "result": ...}  or  {"ok": false, "error": "..."}
    ///
    /// Safety: it listens on localhost only, every request needs the random
    /// token written to the user's own instance file, browser requests (Origin
    /// header) are refused, and model changes are confirmed by the user in Revit.
    /// </summary>
    public sealed class BridgeServer : IDisposable
    {
        const int FirstPort = 48990;
        const int LastPort = 49009;
        static readonly TimeSpan QueueTimeout = TimeSpan.FromSeconds(60);
        /// <summary>Longest wait for a command that finishes later (e.g. a clash detection run).</summary>
        static readonly TimeSpan AsyncTimeout = TimeSpan.FromMinutes(14);

        readonly RevitDispatcher _dispatcher;
        readonly string _revitVersion;
        readonly string _token = NewToken();
        HttpListener _listener;
        string _instanceFile;

        public int Port { get; private set; }
        public bool IsRunning => _listener?.IsListening == true;

        public BridgeServer(RevitDispatcher dispatcher, string revitVersion)
        {
            _dispatcher = dispatcher;
            _revitVersion = revitVersion;
        }

        public void Start()
        {
            for (var port = FirstPort; port <= LastPort; port++)
            {
                var listener = new HttpListener();
                listener.Prefixes.Add("http://localhost:" + port + "/");
                try
                {
                    listener.Start();
                    _listener = listener;
                    Port = port;
                    break;
                }
                catch (HttpListenerException)
                {
                    listener.Close(); // port taken (another Revit?) - try the next one
                }
            }
            if (_listener == null) throw new InvalidOperationException("No free port between " + FirstPort + " and " + LastPort + ".");

            WriteInstanceFile();
            Task.Run(AcceptLoop);
            Log.Info("Bridge listening on port " + Port);
        }

        void WriteInstanceFile()
        {
            var pid = Process.GetCurrentProcess().Id;
            _instanceFile = Path.Combine(Paths.Instances, "revit-" + pid + ".json");
            var info = new JObject
            {
                ["product"] = "revit",
                ["version"] = _revitVersion,
                ["pid"] = pid,
                ["url"] = "http://localhost:" + Port,
                ["token"] = _token,
                ["started"] = DateTime.UtcNow.ToString("o"),
            };
            File.WriteAllText(_instanceFile, info.ToString(), Encoding.UTF8);
        }

        async Task AcceptLoop()
        {
            while (IsRunning)
            {
                HttpListenerContext ctx;
                try { ctx = await _listener.GetContextAsync().ConfigureAwait(false); }
                catch (Exception)
                {
                    if (!IsRunning) break; // listener stopped
                    continue;
                }
                _ = Task.Run(() => Handle(ctx));
            }
        }

        async Task Handle(HttpListenerContext http)
        {
            var req = http.Request;
            try
            {
                if (!string.IsNullOrEmpty(req.Headers["Origin"]))
                {
                    await Reply(http, 403, Error("Browser requests are not allowed.")).ConfigureAwait(false);
                    return;
                }
                if (!TokenMatches(req.Headers["X-KH-Token"]))
                {
                    await Reply(http, 401, Error("Missing or wrong token.")).ConfigureAwait(false);
                    return;
                }
                if (req.HttpMethod != "POST" || req.Url.AbsolutePath.TrimEnd('/') != "/call")
                {
                    await Reply(http, 404, Error("Use POST /call.")).ConfigureAwait(false);
                    return;
                }

                JObject body;
                using (var reader = new StreamReader(req.InputStream, Encoding.UTF8))
                    body = JObject.Parse(await reader.ReadToEndAsync().ConfigureAwait(false));
                var command = body["command"]?.ToString();
                var args = body["args"] as JObject ?? new JObject();

                // Serialise on the main thread too: results may hold lazy Revit queries.
                var result = await _dispatcher.InvokeAsync(uiapp =>
                {
                    var value = CommandRegistry.Run(uiapp, command, args, Origin.Ai);
                    return value is Task<object> later ? (object)later : Serialise(value);
                }, QueueTimeout).ConfigureAwait(false);

                // Commands that finish later (extensions with their own ExternalEvent) return plain data.
                if (result is Task<object> pending)
                {
                    var finished = await Task.WhenAny(pending, Task.Delay(AsyncTimeout)).ConfigureAwait(false);
                    if (finished != pending)
                        throw new TimeoutException("The command is still running in Revit after " + AsyncTimeout.TotalMinutes + " minutes. Check Revit, then ask again.");
                    result = Serialise(await pending.ConfigureAwait(false));
                }

                await Reply(http, 200, new JObject { ["ok"] = true, ["result"] = (JToken)result }).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                var root = e is AggregateException agg ? agg.GetBaseException() : e;
                var expected = root is CommandException || root is TimeoutException || root is JsonException;
                if (!expected) Log.Error("Bridge request failed", root);
                var message = expected ? root.Message : "Revit error: " + root.Message;
                try { await Reply(http, expected ? 400 : 500, Error(message)).ConfigureAwait(false); }
                catch { /* client went away */ }
            }
        }

        static JToken Serialise(object value) => value == null ? JValue.CreateNull() : JToken.FromObject(value);

        static JObject Error(string message) => new JObject { ["ok"] = false, ["error"] = message };

        static async Task Reply(HttpListenerContext http, int status, JObject body)
        {
            var bytes = Encoding.UTF8.GetBytes(body.ToString(Formatting.None));
            http.Response.StatusCode = status;
            http.Response.ContentType = "application/json; charset=utf-8";
            http.Response.ContentLength64 = bytes.Length;
            await http.Response.OutputStream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
            http.Response.Close();
        }

        bool TokenMatches(string given)
        {
            if (string.IsNullOrEmpty(given) || given.Length != _token.Length) return false;
            var diff = 0;
            for (var i = 0; i < given.Length; i++) diff |= given[i] ^ _token[i];
            return diff == 0;
        }

        static string NewToken()
        {
            var bytes = new byte[32];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
        }

        public void Dispose()
        {
            try { _listener?.Stop(); _listener?.Close(); } catch { /* shutting down */ }
            try { if (_instanceFile != null && File.Exists(_instanceFile)) File.Delete(_instanceFile); } catch { /* ignore */ }
        }
    }
}
