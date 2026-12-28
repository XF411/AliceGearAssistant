using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace AliceGearAssistant.Launcher
{
    sealed class ReleaseParagraph
    {
        public string Text;
        /// <summary>几级标题，0 不是标题。</summary>
        public int Level;
        public bool Code;
        public bool Hashed => ReleaseNotes.HasDigest(Text);
        /// <summary>校验值删掉以后剩下的表头、文件名之类。</summary>
        public bool Leftover => ReleaseNotes.IsDigestHeader(Text);
    }
}
