using System;
using System.IO;
using NUnit.Framework;
using PowerCellStudio.Act;
using UnityEditor;
using UnityEngine;

namespace PowerCellStudio.Tests
{
    [Serializable]
    public sealed class ActNodeSerializationProbe : ActNode
    {
        public int intValue = 7;
        public string label = "probe";
        public bool flag = true;

        public override ActNodeRuntime CreateRuntime(ActNodeCompileContext context) => new Runtime();

        private sealed class Runtime : ActNodeRuntime { }
    }

    public class ActAssetTests
    {
        private string _tempFolder;
        private string _assetPath;

        [SetUp]
        public void SetUp()
        {
            _tempFolder = "Assets/__ActAssetTests_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", Path.GetFileName(_tempFolder));
            _assetPath = _tempFolder + "/SerializedAct.asset";
        }

        [TearDown]
        public void TearDown()
        {
            if (AssetDatabase.IsValidFolder(_tempFolder))
            {
                AssetDatabase.DeleteAsset(_tempFolder);
            }
            AssetDatabase.Refresh();
        }

        [Test]
        public void NewAct_HasSingleEmptyDefaultTrackAndZeroDuration()
        {
            var act = ActAsset.CreateNew();
            try
            {
                Assert.That(act.tracks, Is.Not.Null);
                Assert.That(act.tracks.Count, Is.EqualTo(1));
                Assert.That(act.tracks[0], Is.Not.Null);
                Assert.That(act.tracks[0].nodes, Is.Not.Null);
                Assert.That(act.tracks[0].nodes, Is.Empty);
                Assert.That(act.tracks[0].name, Is.Not.Null.And.Not.Empty);
                Assert.That(act.Duration, Is.EqualTo(0f));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(act);
            }
        }

        [Test]
        public void NodeDefaults_AreStableUniqueIdStartZeroAndOneSecondLength()
        {
            var first = new ActNodeSerializationProbe();
            var second = new ActNodeSerializationProbe();

            Assert.That(Guid.TryParse(first.id, out _), Is.True, "Node id must be GUID text.");
            Assert.That(first.id, Is.Not.EqualTo(second.id));
            Assert.That(first.start, Is.EqualTo(0f));
            Assert.That(first.length, Is.EqualTo(1f));
            Assert.That(first.length, Is.GreaterThanOrEqualTo(ActNode.MinLength));
            Assert.That(ActNode.MinLength, Is.EqualTo(0.01f));
            Assert.That(first.End, Is.EqualTo(1f));

            first.start = 2.5f;
            first.length = 0.25f;
            Assert.That(first.End, Is.EqualTo(2.75f));
        }

        [Test]
        public void NodeTimeRangeConstraints_RejectNegativeStartTooShortLengthAndNonFiniteValues()
        {
            var node = new ActNodeSerializationProbe();
            Assert.That(node.HasValidTimeRange, Is.True);

            node.start = -0.001f;
            Assert.That(node.HasValidTimeRange, Is.False);
            node.start = 0f;
            node.length = 0.009f;
            Assert.That(node.HasValidTimeRange, Is.False);
            node.length = ActNode.MinLength;
            Assert.That(node.HasValidTimeRange, Is.True);

            node.length = float.NaN;
            Assert.That(node.HasValidTimeRange, Is.False);
            node.length = float.PositiveInfinity;
            Assert.That(node.HasValidTimeRange, Is.False);
            node.length = 1f;
            node.start = float.NaN;
            Assert.That(node.HasValidTimeRange, Is.False);
            node.start = float.PositiveInfinity;
            Assert.That(node.HasValidTimeRange, Is.False);
        }

        [Test]
        public void EnsureId_OnlyFillsMissingIdsAndAssignNewId_AlwaysChangesTheId()
        {
            var node = new ActNodeSerializationProbe { id = "stable-id" };
            node.EnsureId();
            Assert.That(node.id, Is.EqualTo("stable-id"));

            node.id = null;
            node.EnsureId();
            Assert.That(Guid.TryParse(node.id, out _), Is.True);
            var filled = node.id;
            node.EnsureId();
            Assert.That(node.id, Is.EqualTo(filled));

            node.AssignNewId();
            Assert.That(node.id, Is.Not.EqualTo(filled));
            Assert.That(Guid.TryParse(node.id, out _), Is.True);
        }

        [Test]
        public void Duration_IsMaxEndAcrossAllTracksAndIgnoresMissingEntries()
        {
            var act = ActAsset.CreateNew();
            try
            {
                act.tracks[0].nodes.Add(new ActNodeSerializationProbe { start = 1f, length = 2f });
                var second = new ActTrack { name = "Second" };
                second.nodes.Add(null);
                second.nodes.Add(new ActNodeSerializationProbe { start = 4f, length = 1.5f });
                act.tracks.Add(second);
                act.tracks.Add(null);

                Assert.That(act.Duration, Is.EqualTo(5.5f));

                act.tracks[0].nodes.Clear();
                act.tracks[1].nodes.Clear();
                Assert.That(act.Duration, Is.EqualTo(0f));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(act);
            }
        }

        [Test]
        public void ActAsset_RoundTripsTracksAndSerializeReferenceNodeSubtypesThroughAssetDatabase()
        {
            var act = ActAsset.CreateNew();
            act.tracks[0].name = "Attack";
            act.tracks[0].color = new Color(0.2f, 0.4f, 0.6f, 1f);
            var first = new ActNodeSerializationProbe
            {
                id = "a1", start = 0.5f, length = 1.25f, intValue = 42, label = "slash", flag = false
            };
            var second = new ActNodeSerializationProbe
            {
                start = 2f, length = 0.5f, intValue = -3, label = "hit"
            };
            act.tracks[0].nodes.Add(first);
            act.tracks[0].nodes.Add(second);
            act.tracks[0].nodes.Add(null);
            var secondTrack = new ActTrack { name = "Second", color = Color.green };
            secondTrack.nodes.Add(new ActNodeSerializationProbe { start = 3f, length = 1f, intValue = 99, label = "tail" });
            act.tracks.Add(secondTrack);

            AssetDatabase.CreateAsset(act, _assetPath);
            AssetDatabase.SaveAssets();

            var yaml = File.ReadAllText(_assetPath);
            StringAssert.Contains("ActNodeSerializationProbe", yaml, "The concrete node type must be stored by SerializeReference.");
            StringAssert.Contains("slash", yaml);
            StringAssert.Contains("Attack", yaml);

            AssetDatabase.ImportAsset(_assetPath, ImportAssetOptions.ForceUpdate);
            var reloaded = AssetDatabase.LoadAssetAtPath<ActAsset>(_assetPath);

            Assert.That(reloaded, Is.Not.Null);
            Assert.That(reloaded.tracks.Count, Is.EqualTo(2));
            var reloadedTrack = reloaded.tracks[0];
            Assert.That(reloadedTrack.name, Is.EqualTo("Attack"));
            Assert.That(reloadedTrack.color, Is.EqualTo(new Color(0.2f, 0.4f, 0.6f, 1f)));
            Assert.That(reloadedTrack.nodes.Count, Is.EqualTo(3));
            Assert.That(reloadedTrack.nodes[0], Is.TypeOf<ActNodeSerializationProbe>());
            var reloadedFirst = (ActNodeSerializationProbe)reloadedTrack.nodes[0];
            Assert.That(reloadedFirst.id, Is.EqualTo("a1"));
            Assert.That(reloadedFirst.start, Is.EqualTo(0.5f));
            Assert.That(reloadedFirst.length, Is.EqualTo(1.25f));
            Assert.That(reloadedFirst.intValue, Is.EqualTo(42));
            Assert.That(reloadedFirst.label, Is.EqualTo("slash"));
            Assert.That(reloadedFirst.flag, Is.False);
            var reloadedSecond = (ActNodeSerializationProbe)reloadedTrack.nodes[1];
            Assert.That(reloadedSecond.intValue, Is.EqualTo(-3));
            Assert.That(reloadedSecond.label, Is.EqualTo("hit"));
            Assert.That(reloadedTrack.nodes[2], Is.Null, "A missing managed reference must survive as null.");
            Assert.That(reloaded.tracks[1].name, Is.EqualTo("Second"));
            Assert.That(reloaded.tracks[1].nodes.Count, Is.EqualTo(1));
            Assert.That(((ActNodeSerializationProbe)reloaded.tracks[1].nodes[0]).label, Is.EqualTo("tail"));
            Assert.That(reloaded.Duration, Is.EqualTo(4f));

            // A copy is imported from the on-disk YAML, which also proves a fresh deserialization
            // (independent object) preserves the managed reference subtype and every field.
            var copyPath = _tempFolder + "/ReloadedCopy.asset";
            Assert.That(AssetDatabase.CopyAsset(_assetPath, copyPath), Is.True);
            var fromDisk = AssetDatabase.LoadAssetAtPath<ActAsset>(copyPath);
            Assert.That(fromDisk, Is.Not.Null);
            Assert.That(fromDisk, Is.Not.SameAs(reloaded));
            Assert.That(fromDisk.tracks.Count, Is.EqualTo(2));
            Assert.That(fromDisk.tracks[0].nodes[0], Is.TypeOf<ActNodeSerializationProbe>());
            var fromDiskFirst = (ActNodeSerializationProbe)fromDisk.tracks[0].nodes[0];
            Assert.That(fromDiskFirst.label, Is.EqualTo("slash"));
            Assert.That(fromDiskFirst.intValue, Is.EqualTo(42));
            Assert.That(fromDiskFirst.start, Is.EqualTo(0.5f));
            Assert.That(fromDiskFirst.length, Is.EqualTo(1.25f));
            Assert.That(fromDiskFirst.id, Is.EqualTo("a1"));
            Assert.That(fromDisk.tracks[0].nodes[2], Is.Null);
            Assert.That(((ActNodeSerializationProbe)fromDisk.tracks[1].nodes[0]).label, Is.EqualTo("tail"));
        }
    }
}
