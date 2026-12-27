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
                if (mutex.WaitOne(0)) return;
            }
            catch (AbandonedMutexException) { return; }
            catch (Exception e) when (e is UnauthorizedAccessException || e is WaitHandleCannotBeOpenedException || e is IOException)
            {
                mutex?.Dispose();
                throw new UserError("无法取得安装锁，请关闭另一安装器并核对权限后重试");
            }
            mutex.Dispose();
            throw new UserError("另一个安装器正在处理同一游戏目录，请等它结束后重试");
        }
        public void Dispose()
        {
            mutex.ReleaseMutex();
            mutex.Dispose();
        }
    }
}
