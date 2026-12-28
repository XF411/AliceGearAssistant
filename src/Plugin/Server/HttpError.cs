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
    /// <summary>带状态码的错误，会变成 {"error":"…"}。</summary>
    public sealed class HttpError : Exception
    {
        public readonly int Status;
        public HttpError(int status, string message) : base(message) => Status = status;
    }
}
