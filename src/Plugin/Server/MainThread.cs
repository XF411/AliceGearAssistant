using System;
using System.Collections.Concurrent;
using System.Threading;

namespace AliceGearAssistant
{
    /// <summary>别的线程把活交给游戏主线程，并等结果。</summary>
    public sealed class MainThread
    {
        sealed class Job
        {
            public Func<object> Work;
            public object Result;
            public Exception Error;
            /// <summary>0 等待，1 已开始，2 等的人已经放弃。</summary>
            public int State;
            public readonly ManualResetEventSlim Done = new ManualResetEventSlim();
        }

        readonly ConcurrentQueue<Job> jobs = new ConcurrentQueue<Job>();

        /// <summary>在主线程执行并返回结果。超时抛 TimeoutException，而且之后不会再执行。</summary>
        public T Run<T>(Func<T> work, int timeoutMs = 10000)
        {
            var job = new Job { Work = () => work() };
            jobs.Enqueue(job);
            if (!job.Done.Wait(timeoutMs) && Interlocked.CompareExchange(ref job.State, 2, 0) == 0)
                throw new TimeoutException("游戏主线程没有响应");
            job.Done.Wait();
            if (job.Error != null) throw job.Error;
            return (T)job.Result;
        }

        /// <summary>主线程每帧调用。</summary>
        public void Pump()
        {
            while (jobs.TryDequeue(out var job))
            {
                if (Interlocked.CompareExchange(ref job.State, 1, 0) != 0) continue;
                try { job.Result = job.Work(); }
                catch (Exception e) { job.Error = e; }
                job.Done.Set();
            }
        }
    }
}
