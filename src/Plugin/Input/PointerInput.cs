using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.EventSystems;

namespace AliceGearAssistant
{
    /// <summary>UnityEngine.Input 的替身：虚拟指针接管时给虚拟值，其余时间原样转发真实输入。</summary>
    public static class PointerInput
    {
        public static bool GetMouseButton(int b) => VirtualPointer.Active ? b == 0 && VirtualPointer.Held : Input.GetMouseButton(b);
        public static bool GetMouseButtonDown(int b) => VirtualPointer.Active ? b == 0 && VirtualPointer.PressedThisFrame : Input.GetMouseButtonDown(b);
        public static bool GetMouseButtonUp(int b) => VirtualPointer.Active ? b == 0 && VirtualPointer.ReleasedThisFrame : Input.GetMouseButtonUp(b);
        public static Vector3 get_mousePosition() => VirtualPointer.Active ? (Vector3)VirtualPointer.Position : Input.mousePosition;
        public static Vector2 get_mouseScrollDelta() => VirtualPointer.Active ? Vector2.zero : Input.mouseScrollDelta;
        public static bool get_mousePresent() => VirtualPointer.Active || Input.mousePresent;
        public static int get_touchCount() => VirtualPointer.Active ? 0 : Input.touchCount;
    }
}
