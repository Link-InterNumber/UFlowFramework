using System.Collections.Generic;
using UnityEngine;

namespace PowerCellStudio.Act
{
    /// <summary>
    /// 一份 Act 资产：由若干显式轨道组成的单条时间轴。
    /// One Act asset: a single timeline made of explicit tracks.
    /// </summary>
    [CreateAssetMenu(fileName = "NewAct", menuName = "UFlow/Act/Act Asset", order = 0)]
    public class ActAsset : ScriptableObject
    {
        /// <summary>轨道列表；数组顺序即时间轴中的轨道顺序。Tracks in display order.</summary>
        public List<ActTrack> tracks = new List<ActTrack>();

        /// <summary>所有节点 <c>start + length</c> 的最大值；空 Act 为 0。Longest node end across all tracks; zero for an empty Act.</summary>
        public float Duration
        {
            get
            {
                if (tracks == null)
                {
                    return 0f;
                }

                var duration = 0f;
                for (var i = 0; i < tracks.Count; i++)
                {
                    var track = tracks[i];
                    if (track == null || track.nodes == null)
                    {
                        continue;
                    }

                    for (var j = 0; j < track.nodes.Count; j++)
                    {
                        var node = track.nodes[j];
                        if (node == null)
                        {
                            continue;
                        }

                        var end = node.start + node.length;
                        if (end > duration)
                        {
                            duration = end;
                        }
                    }
                }

                return duration;
            }
        }

        /// <summary>Unity 通过 CreateAssetMenu 新建资产时调用，保证新资产带一条空默认轨道。</summary>
        private void Reset()
        {
            tracks = new List<ActTrack>();
            EnsureDefaultTrack();
        }

        /// <summary>创建一个带一条空默认轨道的新 Act 内存实例。Creates a new in-memory Act with one empty default track.</summary>
        public static ActAsset CreateNew()
        {
            var asset = CreateInstance<ActAsset>();
            asset.tracks = new List<ActTrack> { ActTrack.CreateDefault(1) };
            return asset;
        }

        /// <summary>保证轨道列表存在且至少有一条轨道。Ensures the track list exists and has at least one track.</summary>
        public void EnsureDefaultTrack()
        {
            if (tracks == null)
            {
                tracks = new List<ActTrack>();
            }

            if (tracks.Count == 0)
            {
                tracks.Add(ActTrack.CreateDefault(1));
            }
        }
    }
}
