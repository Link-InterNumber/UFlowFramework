using System;
using System.Collections.Generic;
using UnityEngine;

namespace PowerCellStudio.Act
{
    /// <summary>
    /// Act 中的一条显式轨道。An explicit track inside an Act. Track order is the list order.
    /// </summary>
    [Serializable]
    public class ActTrack
    {
        public const string DefaultName = "Track";
        public const float DefaultRed = 0.30f;
        public const float DefaultGreen = 0.55f;
        public const float DefaultBlue = 0.90f;

        /// <summary>轨道名称。Display name of the track.</summary>
        public string name = DefaultName;

        /// <summary>轨道颜色。Color used to present the track.</summary>
        public Color color = new Color(DefaultRed, DefaultGreen, DefaultBlue, 1f);

        /// <summary>按顺序保存的节点；空引用代表丢失的节点类型。Ordered nodes; null entries represent missing managed references.</summary>
        [SerializeReference]
        public List<ActNode> nodes = new List<ActNode>();

        /// <summary>创建一个带默认名称与颜色的轨道。Creates a track with a default name and color.</summary>
        public static ActTrack CreateDefault(int index)
        {
            return new ActTrack
            {
                name = DefaultName + " " + index,
                color = new Color(DefaultRed, DefaultGreen, DefaultBlue, 1f),
                nodes = new List<ActNode>()
            };
        }

        /// <summary>有效节点数量，忽略空引用。Number of non-null nodes.</summary>
        public int NodeCount
        {
            get
            {
                if (nodes == null)
                {
                    return 0;
                }

                var count = 0;
                for (var i = 0; i < nodes.Count; i++)
                {
                    if (nodes[i] != null)
                    {
                        count++;
                    }
                }

                return count;
            }
        }
    }
}
