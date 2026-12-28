using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace AliceGearAssistant.Launcher.Tests
{
    sealed class BindingErrors : TraceListener
    {
        public override void Write(string message) { }
        public override void WriteLine(string message) => Program.Check("绑定", false, message);
    }
}
