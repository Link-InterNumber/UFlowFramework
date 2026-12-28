using System.Reflection;
using UnityEditor;
using UnityEngine.UIElements;

namespace PowerCellStudio.Editor.Act
{
    /// <summary>
    /// 时间轴节点手势的内置鼠标指针：节点主体用「移动」指针，左右边缘用「水平拉伸」指针。
    /// Unity 6000.3 的 UI Toolkit <see cref="Cursor"/> 只公开 texture/hotspot；内置光标通过 internal 的
    /// defaultCursorId（取值同 <see cref="MouseCursor"/> 枚举）选择，EditorCursorManager 把它交给
    /// EditorGUIUtility.SetCurrentViewCursor。这里在类型初始化时解析一次并缓存，悬停热路径不反射。
    /// </summary>
    internal static class ActEditorCursors
    {
        private static readonly PropertyInfo DefaultCursorId = typeof(Cursor).GetProperty("defaultCursorId",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        private static readonly Cursor MoveArrow = Create(MouseCursor.MoveArrow);
        private static readonly Cursor ResizeHorizontal = Create(MouseCursor.ResizeHorizontal);

        /// <summary>节点块主体（拖动移动）或左右边缘（拉伸时长）对应的指针。</summary>
        public static Cursor ForMode(ActDragMode mode)
        {
            return mode == ActDragMode.Move ? MoveArrow : ResizeHorizontal;
        }

        private static Cursor Create(MouseCursor mouseCursor)
        {
            if (DefaultCursorId == null || !DefaultCursorId.CanWrite)
            {
                return default(Cursor);
            }

            object boxed = default(Cursor);
            DefaultCursorId.SetValue(boxed, (int)mouseCursor, null);
            return (Cursor)boxed;
        }
    }
}
