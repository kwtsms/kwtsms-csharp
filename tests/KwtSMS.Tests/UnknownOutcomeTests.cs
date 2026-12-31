using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using KwtSMS;

namespace KwtSMS.Tests
{
    /// <summary>
    /// Unknown outcome and client reference, against a server on 127.0.0.1. Never calls the live API.
    /// </summary>
    [Collection("HttpClient")]
    public class UnknownOutcomeTests : IDisposable
    {
        // Country code 999 is unassigned, so this can never be a real number.
        private const string Number = "99900000001";
        private const string Ok = "{\"result\":\"OK\",\"msg-id\":\"abc\",\"numbers\":1,\"points-charged\":1,\"balance-after\":9}";

        private readonly HttpClient _originalClient = HttpRequest.Client;
        private readonly string _originalUrl = HttpRequest.BaseUrl;
        private readonly List<IDisposable> _cleanup = new List<IDisposable>();

        public UnknownOutcomeTests()
        {
            Use(new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(10) });
        }

        public void Dispose()
        {
            HttpRequest.Client = _originalClient;
            HttpRequest.BaseUrl = _originalUrl;
            foreach (var item in _cleanup) item.Dispose();
        }

        private void Use(HttpClient client)
        {
            _cleanup.Add(client);
            HttpRequest.Client = client;
        }

        // A reply of null drops the connection after the request was read.
        private sealed class Server : IDisposable
        {
            private readonly TcpListener _listener = new TcpListener(IPAddress.Loopback, 0);
            private readonly Func<int, string?> _reply;
            private int _requests;

            public Server(Func<int, string?> reply)
            {
                _reply = reply;
                _listener.Start();
                _ = Task.Run(Accept);
            }

            public int Requests => Volatile.Read(ref _requests);

            public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

            private async Task Accept()
            {
                try
                {
                    while (true)
                    {
                        var socket = await _listener.AcceptTcpClientAsync();
                        _ = Task.Run(() => Serve(socket));
                    }
                }
                catch (Exception) { /* listener stopped */ }
            }

            private void Serve(TcpClient socket)
            {
                try
                {
                    using (socket)
                    {
                        var stream = socket.GetStream();
                        while (ReadRequest(stream))
                        {
                            var reply = _reply(Interlocked.Increment(ref _requests));
                            if (reply == null) return;
                            var bytes = Encoding.ASCII.GetBytes(reply);
                            stream.Write(bytes, 0, bytes.Length);
                        }
                    }
                }
                catch (IOException) { /* client went away */ }
            }

            private static bool ReadRequest(Stream stream)
            {
                var head = new StringBuilder();
                while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
                {
                    var b = stream.ReadByte();
                    if (b < 0) return false;
                    head.Append((char)b);
                }

                var length = head.ToString().Split('\n')
                    .Where(l => l.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                    .Select(l => int.Parse(l.Substring(15).Trim()))
                    .FirstOrDefault();
                for (var i = 0; i < length; i++)
                {
                    if (stream.ReadByte() < 0) return false;
                }
                return true;
            }

            public void Dispose() => _listener.Stop();
        }

        private static string Http(string body, int status = 200) =>
            $"HTTP/1.1 {status} X\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\n\r\n{body}";

        private Server Serve(Func<int, string?> reply, string scheme = "http")
        {
            var server = new Server(reply);
            _cleanup.Add(server);
            HttpRequest.BaseUrl = $"{scheme}://127.0.0.1:{server.Port}/API/";
            return server;
        }

        private static KwtSmsClient Client() => new KwtSmsClient("testuser", "testpass", "TEST-SENDER", true, "");

        private static void AssertUnknown(SendResult result)
        {
            Assert.Equal("ERROR", result.Result);
            Assert.Equal("UNKNOWN_OUTCOME", result.Code);
            Assert.Equal(HttpRequest.UnknownOutcomeAction, result.Action);
        }

        [Fact]
        public void Read_Timeout_Is_Unknown()
        {
            using var release = new ManualResetEventSlim();
            var server = Serve(_ => { release.Wait(5000); return null; });
            Use(new HttpClient { Timeout = TimeSpan.FromSeconds(1) });

            AssertUnknown(Client().Send(Number, "Hello"));
            release.Set();
            Assert.Equal(1, server.Requests);
        }

        [Fact]
        public void Dropped_Connection_Is_Unknown()
        {
            var server = Serve(_ => null);

            AssertUnknown(Client().Send(Number, "Hello"));
            Assert.Equal(1, server.Requests);
        }

        [Fact]
        public void Dropped_Reused_Connection_Is_Not_Resent()
        {
            var server = Serve(n => n == 1 ? Http(Ok) : null);
            var client = Client();

            Assert.Equal("OK", client.Send(Number, "Hello").Result);
            AssertUnknown(client.Send(Number, "Hello again"));
            Assert.Equal(2, server.Requests);
        }

        [Theory]
        [InlineData(500, "")]
        [InlineData(502, "<html>bad gateway</html>")]
        [InlineData(500, "{\"result\":\"ERROR\"}")]
        [InlineData(503, "{\"result\":\"OK\"}")]
        [InlineData(200, "")]
        [InlineData(200, "not json")]
        [InlineData(200, "[1]")]
        [InlineData(200, "{\"message\":\"hi\"}")]
        [InlineData(403, "<html>blocked</html>")]
        public void Unclear_Reply_Is_Unknown(int status, string body)
        {
            Serve(_ => Http(body, status));

            AssertUnknown(Client().Send(Number, "Hello"));
        }

        [Theory]
        [InlineData(200)]
        [InlineData(403)]
        [InlineData(500)]
        public void Api_Error_Code_Stays(int status)
        {
            Serve(_ => Http("{\"result\":\"ERROR\",\"code\":\"ERR010\",\"description\":\"zero\"}", status));

            Assert.Equal("ERR010", Client().Send(Number, "Hello").Code);
        }

        [Fact]
        public void Connection_Refused_Is_Network_Error()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            HttpRequest.BaseUrl = $"http://127.0.0.1:{port}/API/";

            Assert.Equal("NETWORK_ERROR", Client().Send(Number, "Hello").Code);
        }

        [Fact]
        public void Dns_Failure_Is_Network_Error()
        {
            // Some resolvers take more than 10 seconds to say a name does not exist.
            Use(new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(60) });
            HttpRequest.BaseUrl = "http://kwtsms.invalid/API/";

            Assert.Equal("NETWORK_ERROR", Client().Send(Number, "Hello").Code);
        }

        [Fact]
        public void Tls_Failure_Is_Network_Error()
        {
            // TLS against a plain TCP server: the handshake cannot complete.
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            HttpRequest.BaseUrl = $"https://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/API/";
            _ = Task.Run(() =>
            {
                using var socket = listener.AcceptTcpClient();
                var bytes = Encoding.ASCII.GetBytes("HTTP/1.1 400 Bad Request\r\n\r\n");
                socket.GetStream().Write(bytes, 0, bytes.Length);
                Thread.Sleep(500);
            });

            Assert.Equal("NETWORK_ERROR", Client().Send(Number, "Hello").Code);
            listener.Stop();
        }

        [Fact]
        public void Connect_Timeout_Stays_Timeout()
        {
            var handler = new SocketsHttpHandler
            {
                UseProxy = false,
                ConnectCallback = async (context, token) =>
                {
                    await Task.Delay(Timeout.Infinite, token);
                    return Stream.Null;
                }
            };
            Use(new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(1) });
            HttpRequest.BaseUrl = "http://127.0.0.1:1/API/";

            Assert.Equal("TIMEOUT", Client().Send(Number, "Hello").Code);
        }

        [Fact]
        public void Other_Calls_Keep_Their_Codes()
        {
            Serve(_ => Http("", 500));

            Assert.Equal("NETWORK_ERROR", Client().Status("abc").Code);
        }

        [Fact]
        public void Err038_Is_Final_And_Frees_The_ClientRef()
        {
            var server = Serve(n => n == 1
                ? Http("{\"result\":\"ERROR\",\"code\":\"ERR038\",\"description\":\"blocked\"}", 406)
                : Http(Ok));
            var client = Client();

            var result = client.Send(Number, "Hello", null, "ref-038");

            Assert.Equal("ERROR", result.Result);
            Assert.Equal("ERR038", result.Code);
            Assert.Equal("blocked", result.Description);
            Assert.Equal(ApiErrors.Errors["ERR038"], result.Action);
            Assert.Equal(1, server.Requests);
            Assert.Equal("OK", client.Send(Number, "Hello", null, "ref-038").Result);
            Assert.Equal(2, server.Requests);
        }

        [Fact]
        public void Blocked_Numbers_Are_Read()
        {
            Serve(_ => Http(Ok.Replace("}", ",\"blocked-numbers\":[\"99900000002\"],\"new-field\":1}")));

            var result = Client().Send(new[] { Number, "99900000002" }, "Hello");

            Assert.Equal("OK", result.Result);
            Assert.Equal(new[] { "99900000002" }, result.BlockedNumbers);
        }

        [Fact]
        public void No_Blocked_Numbers_Is_Null()
        {
            Serve(_ => Http(Ok.Replace("}", ",\"new-field\":[1]}")));

            var result = Client().Send(Number, "Hello");

            Assert.Equal("OK", result.Result);
            Assert.Null(result.BlockedNumbers);
        }

        [Fact]
        public void Blocked_Numbers_Of_All_Batches_Are_Joined()
        {
            Serve(n => Http(Ok.Replace("}", ",\"blocked-numbers\":[\"9990000000" + n + "\"]}")));
            var numbers = Enumerable.Range(0, 501).Select(i => "999100" + i.ToString("D5")).ToArray();

            var result = Client().Send(numbers, "Hello");

            Assert.Equal("OK", result.Result);
            Assert.Equal(new[] { "99900000001", "99900000002" }, result.BlockedNumbers);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(129)]
        public void Bad_ClientRef_Sends_Nothing(int length)
        {
            var server = Serve(_ => Http(Ok));

            var result = Client().Send(Number, "Hello", null, new string('x', length));

            Assert.Equal("ERR_INVALID_INPUT", result.Code);
            Assert.Equal(0, server.Requests);
        }

        [Fact]
        public void Same_ClientRef_After_Ok_Sends_Nothing()
        {
            var server = Serve(_ => Http(Ok));
            var client = Client();

            var first = client.Send(Number, "Hello", null, new string('x', 128));
            var second = client.Send(Number, "Hello", null, new string('x', 128));

            Assert.False(first.AlreadySent);
            Assert.True(second.AlreadySent);
            Assert.NotNull(second.Note);
            Assert.Equal("abc", second.MsgId);
            Assert.Equal(1, server.Requests);
        }

        [Fact]
        public void Same_ClientRef_After_Unknown_Sends_Nothing()
        {
            var server = Serve(_ => null);
            var client = Client();

            AssertUnknown(client.Send(Number, "Hello", null, "r1"));
            var second = client.Send(Number, "Hello", null, "r1");

            AssertUnknown(second);
            Assert.False(second.AlreadySent);
            Assert.Equal(1, server.Requests);
        }

        [Fact]
        public async Task Same_ClientRef_While_Running_Is_In_Progress()
        {
            using var release = new ManualResetEventSlim();
            var server = Serve(_ => { release.Wait(5000); return Http(Ok); });
            var client = Client();

            var first = Task.Run(() => client.Send(Number, "Hello", null, "r1"));
            Assert.True(SpinWait.SpinUntil(() => server.Requests == 1, 5000));
            Assert.Equal("SEND_IN_PROGRESS", client.Send(Number, "Hello", null, "r1").Code);
            release.Set();

            Assert.Equal("OK", (await first).Result);
            Assert.Equal(1, server.Requests);
        }

        [Fact]
        public void ClientRef_Is_Free_After_Api_Error()
        {
            var server = Serve(n => n == 1 ? Http("{\"result\":\"ERROR\",\"code\":\"ERR013\"}") : Http(Ok));
            var client = Client();

            Assert.Equal("ERR013", client.Send(Number, "Hello", null, "r1").Code);
            Assert.Equal("OK", client.Send(Number, "Hello", null, "r1").Result);
            Assert.Equal(2, server.Requests);
        }

        [Fact]
        public void ClientRef_Is_Free_After_Network_Error()
        {
            // Port 1 on loopback has no listener: refused before anything is sent.
            HttpRequest.BaseUrl = "http://127.0.0.1:1/API/";
            var client = Client();
            Assert.Equal("NETWORK_ERROR", client.Send(Number, "Hello", null, "r1").Code);

            Serve(_ => Http(Ok));
            Assert.Equal("OK", client.Send(Number, "Hello", null, "r1").Result);
        }

        [Fact]
        public void Only_The_Last_1000_ClientRefs_Are_Kept()
        {
            var server = Serve(_ => Http(Ok));
            var client = Client();

            for (var i = 0; i <= 1000; i++) client.Send(Number, "Hello", null, "r" + i);
            Assert.True(client.Send(Number, "Hello", null, "r1").AlreadySent);
            Assert.False(client.Send(Number, "Hello", null, "r0").AlreadySent);
            Assert.Equal(1002, server.Requests);
        }

        [Theory]
        [InlineData(302)]
        [InlineData(303)]
        [InlineData(307)]
        [InlineData(308)]
        public void Redirect_Is_Unknown_And_Is_Not_Followed(int status)
        {
            // The client the library ships with, not the one the other tests install.
            HttpRequest.Client = _originalClient;
            var server = Serve(n => n == 1
                ? $"HTTP/1.1 {status} X\r\nLocation: /again\r\nContent-Length: 0\r\n\r\n"
                : Http(Ok));

            AssertUnknown(Client().Send(Number, "Hello"));
            Assert.Equal(1, server.Requests);
        }

        [Theory]
        [InlineData(300, "{\"result\":\"ERROR\",\"code\":\"ERR010\",\"description\":\"x\"}")]
        [InlineData(307, "{\"result\":\"ERROR\",\"code\":\"ERR010\",\"description\":\"x\"}")]
        [InlineData(307, "{\"result\":\"OK\",\"msg-id\":\"m1\",\"numbers\":1,\"points-charged\":1,\"balance-after\":9}")]
        [InlineData(200, "{\"result\":null,\"code\":\"ERR010\"}")]
        [InlineData(500, "{\"result\":null,\"code\":\"ERR010\"}")]
        [InlineData(200, "{\"result\":null}")]
        [InlineData(500, "{\"result\":\"OK\",\"msg-id\":\"m1\",\"numbers\":1,\"points-charged\":1,\"balance-after\":9}")]
        [InlineData(503, "{\"result\":\"ERROR\",\"code\":\"X1\"}")]
        public void Reply_That_Is_No_Verdict_Is_Unknown(int status, string body)
        {
            Serve(_ => Http(body, status));
            AssertUnknown(Client().Send(Number, "Hello"));
        }

        private static void AssertReused(SendResult result)
        {
            Assert.Equal("REFERENCE_REUSED", result.Code);
            Assert.Equal("This client reference was already used for a different message.", result.Description);
            Assert.Equal("Use a new reference for each new message.", result.Action);
        }

        [Fact]
        public void Finished_Reference_With_Other_Content_Is_Refused()
        {
            var server = Serve(n => n == 1 ? Http(Ok) : null);
            var client = Client();

            Assert.Equal("OK", client.Send(Number, "Hello", null, "a").Result);
            AssertReused(client.Send(Number, "Another code", null, "a"));
            AssertReused(client.Send("99900000002", "Hello", null, "a"));
            AssertReused(client.Send(Number, "Hello", "OTHER", "a"));
            // The refusals left the first result in place.
            Assert.True(client.Send(Number, "Hello", null, "a").AlreadySent);
            Assert.Equal(1, server.Requests);

            // The same holds for a reference with an unknown outcome.
            AssertUnknown(client.Send(Number, "Hello", null, "b"));
            AssertReused(client.Send(Number, "Another code", null, "b"));
            Assert.Equal(2, server.Requests);
        }

        [Fact]
        public void Number_Order_And_Duplicates_Are_The_Same_Content()
        {
            var server = Serve(_ => Http(Ok));
            var client = Client();

            client.Send(new[] { Number, "99900000002" }, "Hello", null, "a");
            Assert.True(client.Send(new[] { "99900000002", "+" + Number, "99900000002" }, "Hello", null, "a").AlreadySent);
            AssertReused(client.Send(Number, "Hello", null, "a"));
            Assert.Equal(1, server.Requests);
        }

        [Fact]
        public async Task Running_Reference_Is_Compared_And_Never_Dropped()
        {
            Use(new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(120) });
            using var release = new ManualResetEventSlim();
            var server = Serve(n => { if (n == 1) release.Wait(120000); return Http(Ok); });
            var client = Client();

            var first = Task.Run(() => client.Send(Number, "Hello", null, "a"));
            Assert.True(SpinWait.SpinUntil(() => server.Requests == 1, 5000));
            try
            {
                AssertReused(client.Send(Number, "Another code", null, "a"));
                for (var i = 0; i < 1000; i++) client.Send(Number, "Hello", null, "r" + i);
                Assert.Equal("SEND_IN_PROGRESS", client.Send(Number, "Hello", null, "a").Code);
                // The oldest finished reference made room instead.
                Assert.False(client.Send(Number, "Hello", null, "r0").AlreadySent);
            }
            finally
            {
                release.Set();
            }
            Assert.Equal("OK", (await first).Result);
        }

        private static string[] Numbers(int count) =>
            Enumerable.Range(0, count).Select(i => (99900000001L + i).ToString()).ToArray();

        [Fact]
        public void ClientRef_With_Over_500_Numbers_Sends_Nothing()
        {
            var server = Serve(_ => Http(Ok));

            var result = Client().Send(Numbers(501), "Hello", null, "r1");

            Assert.Equal("ERR_INVALID_INPUT", result.Code);
            Assert.Equal(0, server.Requests);
        }

        [Fact]
        public void ClientRef_Counts_Numbers_After_Duplicates_Are_Removed()
        {
            var server = Serve(_ => Http(Ok));
            var numbers = Numbers(500).Concat(Numbers(5)).ToArray();

            Assert.Equal("OK", Client().Send(numbers, "Hello", null, "r1").Result);
            Assert.Equal(1, server.Requests);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Bulk_With_Nothing_Accepted_And_A_Lost_Batch_Is_Unknown(bool firstIsApiError)
        {
            var error = Http("{\"result\":\"ERROR\",\"code\":\"ERR010\"}");
            Serve(n => firstIsApiError && n == 1 ? error : null);

            var result = Client().Send(Numbers(550), "Hello");

            AssertUnknown(result);
            Assert.Equal(2, result.Errors!.Count);
        }

        [Fact]
        public void Bulk_Lists_The_Lost_Batch_And_Continues()
        {
            var server = Serve(n => n == 2 ? null : Http(Ok));
            var result = Client().Send(Numbers(1050), "Hello");

            Assert.Equal("PARTIAL", result.Result);
            var lost = Assert.Single(result.Errors!);
            Assert.Equal(2, lost.Batch);
            Assert.Equal("UNKNOWN_OUTCOME", lost.Code);
            Assert.Equal(500, lost.Numbers.Count);
            Assert.Equal(HttpRequest.UnknownOutcomeAction, result.Action);
            Assert.Equal(3, server.Requests);
        }
    }
}
