using System;
using System.Collections.Concurrent;
using System.Threading;

namespace AliceGearAssistant
{
    sealed class MainThreadJob
    {
        public Func<object> Work;
        public object Result;
        public Exception Error;
        /// <summary>0 等待，1 已开始，2 等的人已经放弃。</summary>
        public int State;
        public readonly ManualResetEventSlim Done = new ManualResetEventSlim();
    }
}
