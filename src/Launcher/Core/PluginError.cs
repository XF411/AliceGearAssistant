using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AliceGearAssistant.Launcher
{
    /// <summary>插件返回的错误。</summary>
    public sealed class PluginError : Exception
    {
        public readonly int Status;
        public PluginError(int status, string message) : base(message) => Status = status;
    }
}
