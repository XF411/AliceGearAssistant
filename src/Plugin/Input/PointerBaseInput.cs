using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.EventSystems;

namespace AliceGearAssistant
{
    /// <summary>给 EventSystem 的输入模块用的同一套替身。</summary>
    public sealed class PointerBaseInput : BaseInput
    {
        public override Vector2 mousePosition => PointerInput.get_mousePosition();
        public override Vector2 mouseScrollDelta => PointerInput.get_mouseScrollDelta();
        public override bool mousePresent => PointerInput.get_mousePresent();
        public override int touchCount => PointerInput.get_touchCount();
        public override bool GetMouseButton(int b) => PointerInput.GetMouseButton(b);
        public override bool GetMouseButtonDown(int b) => PointerInput.GetMouseButtonDown(b);
        public override bool GetMouseButtonUp(int b) => PointerInput.GetMouseButtonUp(b);
    }
}
