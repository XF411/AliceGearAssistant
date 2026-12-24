using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace AliceGearAssistant
{
    public sealed class HttpRequest
    {
        public string Method, Path, Query, Body;
    }

    /// <summary>带状态码的错误，会变成 {"error":"…"}。</summary>
    public sealed class HttpError : Exception
    {
        public readonly int Status;
        public HttpError(int status, string message) : base(message) => Status = status;
    }

    /// <summary>
    /// 只够本机启动器用的小型 HTTP 服务：只听 127.0.0.1，端口由系统随机分配，
    /// 每个请求都要带令牌。网页发来的请求（带 Origin）一律拒绝。
    /// </summary>
    public sealed class HttpServer
    {
        const int MaxHeader = 16 * 1024, MaxBody = 64 * 1024, TimeoutMs = 15000;

        readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
        readonly Func<HttpRequest, object> handle;
        volatile bool stopped;

        public readonly string Token = NewToken();
        public int Port { get; private set; }

        /// <summary>handle 返回的对象会写成 JSON；要报错就抛 HttpError。它在工作线程上被调用。</summary>
        public HttpServer(Func<HttpRequest, object> handle) => this.handle = handle;

        public void Start()
        {
            listener.Start();
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            new Thread(Accept) { IsBackground = true, Name = "AliceGearAssistant.Http" }.Start();
        }

        public void Stop()
        {
            stopped = true;
            listener.Stop();
        }

        void Accept()
        {
            while (!stopped)
            {
                try
                {
                    var client = listener.AcceptTcpClient();
                    ThreadPool.QueueUserWorkItem(_ => Serve(client));
                }
                catch (Exception e)
                {
                    if (stopped) return;
                    Log.Warn("本机接口出错：" + e.Message);
                    Thread.Sleep(200);
                }
            }
        }

        void Serve(TcpClient client)
        {
            using (client)
            {
                try
                {
                    client.ReceiveTimeout = client.SendTimeout = TimeoutMs;
                    var stream = client.GetStream();
                    int status = 200;
                    object result;
                    try { result = handle(Read(stream)); }
                    catch (HttpError e) { status = e.Status; result = Error(e.Message); }
                    catch (TimeoutException e) { status = 503; result = Error(e.Message); }
                    catch (IOException) { return; }
                    catch (Exception e) { Log.Error("处理请求出错：" + e); status = 500; result = Error(e.Message); }
                    Write(stream, status, Json.Write(result));
                    if (status != 200) Drain(client, stream);
                }
                catch (Exception e) when (e is IOException || e is SocketException || e is ObjectDisposedException) { }
            }
        }

        /// <summary>提前报错时对方可能还在发。读掉剩下的再关，否则对方只会看到连接被重置。</summary>
        static void Drain(TcpClient client, Stream stream)
        {
            client.Client.Shutdown(SocketShutdown.Send);
            client.ReceiveTimeout = 1000;
            var buffer = new byte[8192];
            for (var i = 0; i < 64 && stream.Read(buffer, 0, buffer.Length) > 0; i++) { }
        }

        static object Error(string message) => new Dictionary<string, object> { ["error"] = message };

        HttpRequest Read(Stream stream)
        {
            // 读到空行为止是请求头，后面可能已经带了一部分正文
            var data = new List<byte>();
            var buffer = new byte[4096];
            int end;
            while ((end = HeaderEnd(data)) < 0)
            {
                if (data.Count > MaxHeader) throw new HttpError(431, "请求头太长");
                var n = stream.Read(buffer, 0, buffer.Length);
                if (n <= 0) throw new IOException("连接断开");
                data.AddRange(new ArraySegment<byte>(buffer, 0, n));
            }
            var bytes = data.ToArray();
            var lines = Encoding.ASCII.GetString(bytes, 0, end).Split(new[] { "\r\n" }, StringSplitOptions.None);
            var first = lines[0].Split(' ');
            if (first.Length != 3) throw new HttpError(400, "请求格式不对");
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 1; i < lines.Length; i++)
            {
                var colon = lines[i].IndexOf(':');
                if (colon > 0) headers[lines[i].Substring(0, colon).Trim()] = lines[i].Substring(colon + 1).Trim();
            }
            Check(headers);

            var length = 0;
            if (headers.TryGetValue("Content-Length", out var text) && (!int.TryParse(text, out length) || length < 0)) throw new HttpError(400, "Content-Length 不对");
            if (headers.ContainsKey("Transfer-Encoding")) throw new HttpError(411, "请带 Content-Length");
            if (length > MaxBody) throw new HttpError(413, "请求太大");
            var body = new byte[length];
            var got = Math.Min(length, bytes.Length - end - 4);
            Array.Copy(bytes, end + 4, body, 0, got);
            while (got < length)
            {
                var n = stream.Read(body, got, length - got);
                if (n <= 0) throw new IOException("连接断开");
                got += n;
            }
            var url = first[1].Split(new[] { '?' }, 2);
            return new HttpRequest { Method = first[0], Path = url[0], Query = url.Length > 1 ? url[1] : "", Body = Encoding.UTF8.GetString(body) };
        }

        void Check(Dictionary<string, string> headers)
        {
            if (headers.ContainsKey("Origin")) throw new HttpError(403, "不接受网页发来的请求");
            headers.TryGetValue("Host", out var host);
            if (host != "127.0.0.1:" + Port && host != "localhost:" + Port) throw new HttpError(403, "Host 不对");
            headers.TryGetValue("X-Token", out var token);
            if (!Same(token ?? "", Token)) throw new HttpError(401, "令牌不对");
        }

        /// <summary>比较耗时与内容无关，不会从时间差泄露令牌。</summary>
        static bool Same(string a, string b)
        {
            var diff = a.Length ^ b.Length;
            for (var i = 0; i < a.Length; i++) diff |= a[i] ^ b[i % b.Length];
            return diff == 0;
        }

        static int HeaderEnd(List<byte> d)
        {
            for (var i = 3; i < d.Count; i++)
                if (d[i] == 10 && d[i - 1] == 13 && d[i - 2] == 10 && d[i - 3] == 13) return i - 3;
            return -1;
        }

        static void Write(Stream stream, int status, string json)
        {
            var body = Encoding.UTF8.GetBytes(json);
            var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {status} {(status == 200 ? "OK" : "Error")}\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n");
            stream.Write(head, 0, head.Length);
            stream.Write(body, 0, body.Length);
            stream.Flush();
        }

        static string NewToken()
        {
            var bytes = new byte[32];
            using (var random = RandomNumberGenerator.Create()) random.GetBytes(bytes);
            return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
        }
    }
}
