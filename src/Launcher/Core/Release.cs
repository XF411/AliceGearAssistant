using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;

namespace AliceGearAssistant.Launcher
{
    /// <summary>发布页上的一版。</summary>
    public sealed class Release
    {
        public string Version { get; set; }
        /// <summary>发布日期，读不出来是空字符串。</summary>
        public string Date { get; set; }
        public List<NoteLine> Notes { get; set; }
    }
}
