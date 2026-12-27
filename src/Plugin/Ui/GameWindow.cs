using UnityEngine;
using UnityEngine.UI;

namespace AliceGearAssistant
{
    /// <summary>一个打开着的窗口。</summary>
    public sealed class GameWindow
    {
        /// <summary>外框：小窗、全屏窗或标题阶段的窗。登录奖励没有外框，和 Body 是同一个。</summary>
        public Component Frame;
        /// <summary>内容。它的类型决定这是什么窗；还没载入时是 null。</summary>
        public Component Body;
        /// <summary>开窗动画做完了。</summary>
        public bool Ready;

        public string BodyType => Body ? Body.GetType().FullName : "";
        public bool IsDanger => Body && SafetyRules.IsDangerWindow(BodyType, Body.name);

        /// <summary>关闭或取消按钮；没有就是 null。通用对话框请用 Windows.Close 和 Windows.Answer。</summary>
        public Component CloseButton
        {
            get
            {
                foreach (var name in new[] { "closeBtn_", "cancelBtn_", "cancelBuyBtn_", "noBtn_", "backBtn_", "close_", "closeButton_", "okBtn_" })
                    if (Peek.Get<Component>(Body, name) is Button b && Ui.Visible(b)) return b;
                return Peek.Get<Component>(Frame, "closeBtn_") is Button f && Ui.Visible(f) ? f : null;
            }
        }
    }
}
