using System.Collections;
using UnityEngine;

namespace AliceGearAssistant
{
    /// <summary>新手引导的箭头和角色提示。</summary>
    public static class Guide
    {
        public static readonly ApiGroup Api = new ApiGroup("新手引导");

        static readonly GameType Arrow = Api.Type("Common.TutorialMask.Arrow");
        static readonly GameMember arrowTarget = Arrow.Member("btn_");
        static readonly GameType Talk = Api.Type("Common.TutorialMask.Hitokoe");
        static readonly GameMember talkArea = Talk.Member("mainPIC_");
        static readonly GameMember talkText = Talk.Member("msgLbl_");

        /// <summary>有箭头或角色提示在等操作。只有文字、不用点的箭头不算。</summary>
        public static bool Active => Ui.Find(Talk) || ArrowTarget() != null;

        static Component ArrowTarget()
        {
            var arrow = Ui.Find(Arrow);
            var target = arrow ? arrowTarget.Get<Component>(arrow) : null;
            return Ui.Visible(target) ? target : null;
        }

        /// <summary>
        /// 走一步引导：点箭头指的位置，或点掉一句提示。没有引导就什么也不做。
        /// 会推进教程，只给明确要推进度的任务用，日常任务遇到引导应该停下。
        /// </summary>
        public static IEnumerator Step()
        {
            var talk = Ui.Find(Talk);
            if (talk)
            {
                var area = talkArea.Get<Component>(talk);
                string Text() => Peek.Get<string>(talkText.Get(talk), "text");
                var before = Text();
                yield return Ui.Tap("看提示", () => area, () => area, () => !talk || Text() != before);
                yield break;
            }
            var target = ArrowTarget();
            if (!target) yield break;
            // 箭头分两种：一种自己挡在上面，一种只指位置、点击会落到下面的按钮上。所以按位置点，不要求点中箭头
            var root = target.transform.root;
            yield return Ui.Tap("跟着箭头点", () => target, () => root, () => !target || !Ui.Visible(target));
        }
    }
}
