using System.Collections.Generic;
using PowerCellStudio.Act;
using UnityEditor;

namespace PowerCellStudio.Editor.Act
{
    /// <summary>
    /// 节点属性面板与编辑命令共用的序列化路径与字段枚举。所有写入都经
    /// <see cref="SerializedObject"/> / <see cref="SerializedProperty"/>，因此保留 Undo 与标准 PropertyDrawer。
    /// Shared SerializedProperty helpers for the inspector and edit commands. Writes go through
    /// SerializedObject/SerializedProperty so Undo and standard PropertyDrawers keep working.
    /// </summary>
    public static class ActNodeProperties
    {
        /// <summary>
        /// 定位轨道内节点的托管引用属性；参数无效时返回 null。返回的属性仅在调用方持有的
        /// SerializedObject 及当前数组结构有效时可用。
        /// Finds the node property at the given indices, or null when invalid/out of date.
        /// </summary>
        public static SerializedProperty Find(SerializedObject serialized, int trackIndex, int nodeIndex)
        {
            if (serialized == null || trackIndex < 0 || nodeIndex < 0)
            {
                return null;
            }

            return serialized.FindProperty("tracks.Array.data[" + trackIndex + "].nodes.Array.data[" + nodeIndex + "]");
        }

        /// <summary>
        /// 同时修改公共 start / length：先在内存资源上做与拖动相同的约束校验（≥ 0、≥ 0.01、不与同轨道
        /// 其他节点重叠），通过后经 SerializedProperty 写回并产生 Undo；失败返回中文原因且不记录 Undo、不改资产。
        /// Rejects invalid or overlapping time edits before recording Undo. Returns null on success.
        /// </summary>
        public static string EditTime(SerializedObject serialized, int trackIndex, int nodeIndex, float start,
            float length)
        {
            var asset = serialized == null ? null : serialized.targetObject as ActAsset;
            if (asset == null || asset.tracks == null || trackIndex < 0 || trackIndex >= asset.tracks.Count)
            {
                return "找不到轨道";
            }

            var track = asset.tracks[trackIndex];
            if (track == null || track.nodes == null || nodeIndex < 0 || nodeIndex >= track.nodes.Count ||
                track.nodes[nodeIndex] == null)
            {
                return "找不到节点";
            }

            var error = ActTimelineEdits.RangeError(track, start, length, nodeIndex);
            if (error != null)
            {
                return error;
            }

            var current = track.nodes[nodeIndex];
            if (current.start == start && current.length == length)
            {
                return null;
            }

            Undo.IncrementCurrentGroup();
            serialized.UpdateIfRequiredOrScript();
            var property = Find(serialized, trackIndex, nodeIndex);
            var startProperty = property == null ? null : property.FindPropertyRelative(nameof(ActNode.start));
            var lengthProperty = property == null ? null : property.FindPropertyRelative(nameof(ActNode.length));
            if (startProperty == null || lengthProperty == null)
            {
                return "找不到节点的时间属性";
            }

            startProperty.floatValue = start;
            lengthProperty.floatValue = length;
            if (serialized.ApplyModifiedProperties())
            {
                EditorUtility.SetDirty(asset);
            }

            return null;
        }

        /// <summary>
        /// 枚举节点的直接可见子属性（用于自动字段面板）：跳过公共区的 id / start / length，
        /// 其余字段交给 <see cref="UnityEditor.UIElements.PropertyField"/>，由标准 PropertyDrawer 绘制；
        /// 嵌套结构由各字段自己的绘制器负责，不在此递归展开。
        /// Enumerates direct visible serialized fields except the shared id/start/length controls.
        /// </summary>
        public static IEnumerable<SerializedProperty> Fields(SerializedProperty node)
        {
            if (node == null)
            {
                yield break;
            }

            var field = node.Copy();
            var depth = node.depth + 1;
            if (!field.NextVisible(true))
            {
                yield break;
            }

            do
            {
                if (field.depth != depth)
                {
                    yield break;
                }

                if (field.name != nameof(ActNode.id) && field.name != nameof(ActNode.start) &&
                    field.name != nameof(ActNode.length))
                {
                    yield return field.Copy();
                }
            } while (field.NextVisible(false));
        }
    }
}
