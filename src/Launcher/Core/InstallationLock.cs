using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace AliceGearAssistant.Launcher
{
    /// <summary>两个安装器按同一根目录串行写入，不在玩家目录创建锁文件。</summary>
    sealed class InstallationLock : IDisposable
    {
        readonly Mutex mutex;
        public InstallationLock(string root)
        {
            var normalized = Path.GetFullPath(root).TrimEnd('\\', '/').ToUpperInvariant();
            string name;
            using (var sha = SHA256.Create())
                name = @"Local\AliceGear.Install." + BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(normalized))).Replace("-", "");
            try
            {
                mutex = new Mutex(false, name);
                if (mutex.WaitOne(60000)) return;      // 对方几秒就做完，等一等，不用玩家再点
            }
            catch (AbandonedMutexException) { return; }
            catch (Exception e) when (e is UnauthorizedAccessException || e is WaitHandleCannotBeOpenedException || e is IOException)
            {
                mutex?.Dispose();
                throw new UserError("另一个安装器正以管理员身份运行。请关掉它（或者重启电脑），再点一次");
            }
            mutex.Dispose();
            throw new UserError("另一个安装器一直没做完。请关掉它（或者重启电脑），再点一次");
        }
        public void Dispose()
        {
            mutex.ReleaseMutex();
            mutex.Dispose();
        }
    }
}
