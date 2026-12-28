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
}
