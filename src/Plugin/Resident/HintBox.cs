using System.Linq;
using UnityEngine;

namespace AliceGearAssistant
{
    /// <summary>左上角的一行提示。没有字时整个组件关掉，不让 IMGUI 每帧空跑。</summary>
    public sealed class HintBox : MonoBehaviour
    {
        static readonly string[] fonts = { "Microsoft YaHei UI", "Microsoft YaHei", "SimHei", "SimSun", "Yu Gothic UI", "Meiryo" };

        Font font;
        GUIStyle style;
        string wanted, shown, text;
        Vector2 size;
        bool told;

        void Awake()
        {
            useGUILayout = false;
            enabled = false;
        }

        /// <summary>line 是 null 就不显示。</summary>
        public void Show(string line)
        {
            if (line == wanted) return;
            wanted = line;
            enabled = line != null;
        }

        void OnGUI()
        {
            if (wanted == null || Event.current.type != EventType.Repaint) return;
            if (style == null)
            {
                font = Font.CreateDynamicFontFromOSFont(fonts, 14);
                style = new GUIStyle(GUI.skin.box) { font = font, fontSize = 14, alignment = TextAnchor.MiddleCenter, wordWrap = false };
                style.normal.textColor = Color.white;
            }
            if (shown != wanted)
            {
                shown = wanted;
                text = Readable(wanted);
                size = style.CalcSize(new GUIContent(text));
            }
            GUI.Box(new Rect(8, 32, Mathf.Min(size.x + 16, Screen.width - 16), size.y + 6), text, style);
        }

        /// <summary>系统里没有带中文的字体时，换成英文，不留一排方块。</summary>
        string Readable(string line)
        {
            if (font && line.All(c => c < 128 || font.HasCharacter(c))) return line;
            if (!told) { told = true; Log.Warn("系统字体显示不了中文，左上角提示改用英文"); }
            return line.Contains("正在打") ? "AUTO ON" : line.Contains("已打开") ? "AUTO READY" : "AUTO OFF";
        }
    }
}
