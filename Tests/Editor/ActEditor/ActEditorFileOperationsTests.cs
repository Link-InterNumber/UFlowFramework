using System.Collections.Generic;
using NUnit.Framework;
using PowerCellStudio.Act;
using PowerCellStudio.Editor.Act;
using UnityEditor;
using UnityEngine;

namespace PowerCellStudio.Tests
{
    public class ActEditorFileOperationsTests : ActEditorTestBase
    {
        private ActEditorSession _session;

        [SetUp]
        public void SetUpSession()
        {
            _session = new ActEditorSession(Settings);
        }

        [TearDown]
        public void TearDownSession()
        {
            _session?.Dispose();
            _session = null;
        }

        [Test]
        public void CreateNew_WhenRootDirectoryMissing_CreatesFolderAndActWithOneEmptyTrack()
        {
            var nestedRoot = TempRoot + "/Missing/NestedActRoot";
            Assert.That(_session.TrySetRootDirectory(nestedRoot, out var rootError), Is.True, rootError);
            Assert.That(AssetDatabase.IsValidFolder(nestedRoot), Is.False);

            Assert.That(_session.TryCreateNew(out var error), Is.True, error);

            Assert.That(AssetDatabase.IsValidFolder(nestedRoot), Is.True);
            Assert.That(_session.CurrentAssetPath, Does.StartWith(nestedRoot + "/"));
            Assert.That(_session.CurrentAsset, Is.Not.Null);
            Assert.That(_session.CurrentAsset.tracks.Count, Is.EqualTo(1));
            Assert.That(_session.CurrentAsset.tracks[0].nodes, Is.Empty);
            Assert.That(_session.CurrentAsset.Duration, Is.EqualTo(0f));
            Assert.That(FileExists(_session.CurrentAssetPath), Is.True);
            Assert.That(Settings.ActRootDirectory, Is.EqualTo(nestedRoot));
        }

        [Test]
        public void CreateNew_RepeatedNames_FindsUniquePathsAndKeepsEarlierAssets()
        {
            Assert.That(_session.TryCreateNew(out var error, "Attack"), Is.True, error);
            var firstPath = _session.CurrentAssetPath;
            Assert.That(_session.TryCreateNew(out error, "Attack"), Is.True, error);
            var secondPath = _session.CurrentAssetPath;
            Assert.That(_session.TryCreateNew(out error, "Attack"), Is.True, error);
            var thirdPath = _session.CurrentAssetPath;

            Assert.That(new[] { firstPath, secondPath, thirdPath }, Is.Unique);
            Assert.That(firstPath, Is.EqualTo(TempRoot + "/Attack.asset"));
            Assert.That(secondPath, Is.EqualTo(TempRoot + "/Attack 1.asset"));
            Assert.That(thirdPath, Is.EqualTo(TempRoot + "/Attack 2.asset"));
            Assert.That(_session.AllEntries.Count, Is.EqualTo(3));
            foreach (var entry in _session.AllEntries)
            {
                Assert.That(entry.Asset.tracks.Count, Is.EqualTo(1));
            }
        }

        [Test]
        public void Duplicate_ReissuesEveryNodeIdAndSelectsIndependentCopy()
        {
            Assert.That(_session.TryCreateNew(out var error, "Original"), Is.True, error);
            var originalPath = _session.CurrentAssetPath;
            var original = _session.CurrentAsset;
            var first = new ActNodeSerializationProbe { id = "keep-original-1", start = 0f, length = 1f, label = "first" };
            var second = new ActNodeSerializationProbe { id = "keep-original-2", start = 2f, length = 0.5f, label = "second" };
            original.tracks[0].nodes.Add(first);
            original.tracks[0].nodes.Add(second);
            original.tracks.Add(new ActTrack { name = "Extra" });
            var originalExtra = new ActNodeSerializationProbe { start = 1f, length = 1f, label = "extra" };
            original.tracks[1].nodes.Add(originalExtra);
            var originalExtraId = originalExtra.id;
            EditorUtility.SetDirty(original);
            AssetDatabase.SaveAssets();

            Assert.That(_session.TryDuplicateCurrent(out error), Is.True, error);

            var copyPath = _session.CurrentAssetPath;
            Assert.That(copyPath, Is.Not.EqualTo(originalPath));
            Assert.That(copyPath, Is.EqualTo(TempRoot + "/Original Copy.asset"));
            Assert.That(_session.CurrentAsset, Is.Not.SameAs(original));
            Assert.That(_session.AllEntries.Count, Is.EqualTo(2));

            var copy = AssetDatabase.LoadAssetAtPath<ActAsset>(copyPath);
            Assert.That(copy, Is.Not.Null);
            Assert.That(copy.tracks.Count, Is.EqualTo(2));
            Assert.That(copy.tracks[1].name, Is.EqualTo("Extra"));
            Assert.That(copy.tracks[0].nodes[0], Is.TypeOf<ActNodeSerializationProbe>());
            var copiedFirst = (ActNodeSerializationProbe)copy.tracks[0].nodes[0];
            var copiedSecond = (ActNodeSerializationProbe)copy.tracks[0].nodes[1];
            var copiedExtra = (ActNodeSerializationProbe)copy.tracks[1].nodes[0];
            Assert.That(copiedFirst.id, Is.Not.EqualTo("keep-original-1"));
            Assert.That(copiedSecond.id, Is.Not.EqualTo("keep-original-2"));
            Assert.That(copiedExtra.id, Is.Not.EqualTo(originalExtraId));
            Assert.That(copiedFirst.id, Is.Not.EqualTo(copiedSecond.id));
            Assert.That(copiedFirst.id, Is.Not.EqualTo(copiedExtra.id));
            Assert.That(copiedFirst.label, Is.EqualTo("first"));
            Assert.That(copiedSecond.start, Is.EqualTo(2f));
            Assert.That(copiedExtra.label, Is.EqualTo("extra"));

            var reloadedOriginal = AssetDatabase.LoadAssetAtPath<ActAsset>(originalPath);
            Assert.That(((ActNodeSerializationProbe)reloadedOriginal.tracks[0].nodes[0]).id, Is.EqualTo("keep-original-1"));
            Assert.That(((ActNodeSerializationProbe)reloadedOriginal.tracks[1].nodes[0]).id, Is.EqualTo(originalExtraId));
        }

        [Test]
        public void Rename_UpdatesOpenActPathWithoutChangingNodeIds_AndRejectsInvalidOrCollidingNames()
        {
            Assert.That(_session.TryCreateNew(out var error, "Before"), Is.True, error);
            var asset = _session.CurrentAsset;
            var node = new ActNodeSerializationProbe { id = "stable-node-id", start = 1f, length = 2f };
            asset.tracks[0].nodes.Add(node);
            EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssets();
            Assert.That(_session.TryCreateNew(out error, "Occupied"), Is.True, error);
            Assert.That(_session.Open(TempRoot + "/Before.asset"), Is.True);

            Assert.That(_session.TryRenameCurrent("After", out error), Is.True, error);
            Assert.That(_session.CurrentAssetPath, Is.EqualTo(TempRoot + "/After.asset"));
            Assert.That(_session.CurrentAsset, Is.SameAs(asset));
            Assert.That(AssetDatabase.LoadAssetAtPath<ActAsset>(TempRoot + "/After.asset"), Is.SameAs(asset));
            Assert.That(AssetDatabase.LoadAssetAtPath<ActAsset>(TempRoot + "/Before.asset"), Is.Null);
            Assert.That(((ActNodeSerializationProbe)_session.CurrentAsset.tracks[0].nodes[0]).id, Is.EqualTo("stable-node-id"));

            foreach (var badName in new[] { "", "   ", "bad/name", "bad\\name", "bad:name", ".." })
            {
                Assert.That(_session.TryRenameCurrent(badName, out error), Is.False, "Should reject name: " + badName);
                Assert.That(error, Is.Not.Null.And.Not.Empty);
                Assert.That(_session.CurrentAssetPath, Is.EqualTo(TempRoot + "/After.asset"));
            }

            Assert.That(_session.TryRenameCurrent("Occupied", out error), Is.False);
            Assert.That(error, Is.Not.Null.And.Not.Empty);
            Assert.That(_session.CurrentAssetPath, Is.EqualTo(TempRoot + "/After.asset"));
            Assert.That(_session.CurrentAsset, Is.SameAs(asset));
        }

        [Test]
        public void DeleteCurrent_ClearsSelectionAndRemovesAsset_AndNotifies()
        {
            Assert.That(_session.TryCreateNew(out var error, "ToDelete"), Is.True, error);
            var path = _session.CurrentAssetPath;
            var changes = 0;
            var listChanges = 0;
            _session.CurrentAssetChanged += () => changes++;
            _session.CatalogChanged += () => listChanges++;

            Assert.That(_session.TryDeleteCurrent(out error), Is.True, error);

            Assert.That(_session.CurrentAsset, Is.Null);
            Assert.That(_session.CurrentAssetPath, Is.Null);
            Assert.That(_session.HasCurrentAsset, Is.False);
            Assert.That(AssetDatabase.LoadAssetAtPath<ActAsset>(path), Is.Null);
            Assert.That(FileExists(path), Is.False);
            Assert.That(changes, Is.GreaterThanOrEqualTo(1));
            Assert.That(listChanges, Is.GreaterThanOrEqualTo(1));
            Assert.That(_session.VisibleEntries, Is.Empty);
            Assert.That(_session.TryDeleteCurrent(out error), Is.False, "Deleting without an open Act must fail safely.");
        }

        [Test]
        public void ExternalAssetCreationAndDeletion_RefreshesCacheAutomatically()
        {
            var entries = _session.AllEntries;
            Assert.That(entries, Is.Empty);
            var path = TempRoot + "/External.asset";
            Assert.That(ActFileOperations.TryCreateNew(TempRoot, "External", out var createdPath, out var error), Is.True, error);
            Assert.That(createdPath, Is.EqualTo(path));

            Assert.That(_session.AllEntries.Count, Is.EqualTo(1), "Creation outside the session must refresh the list.");
            Assert.That(_session.AllEntries[0].Name, Is.EqualTo("External"));
            Assert.That(_session.Open(path), Is.True);
            var currentChanges = 0;
            _session.CurrentAssetChanged += () => currentChanges++;

            Assert.That(AssetDatabase.DeleteAsset(path), Is.True);

            Assert.That(_session.AllEntries, Is.Empty, "Deletion outside the session must refresh the list.");
            Assert.That(_session.CurrentAsset, Is.Null, "Deleting the open asset externally must clear the selection.");
            Assert.That(_session.CurrentAssetPath, Is.Null);
            Assert.That(currentChanges, Is.GreaterThanOrEqualTo(1));
        }

        [Test]
        public void ExternalRenameOfOpenAct_KeepsItOpenAndFollowsTheNewPath()
        {
            Assert.That(_session.TryCreateNew(out var error, "OriginalName"), Is.True, error);
            var oldPath = _session.CurrentAssetPath;
            var asset = _session.CurrentAsset;

            var moveError = AssetDatabase.MoveAsset(oldPath, TempRoot + "/MovedName.asset");
            Assert.That(moveError, Is.Null.Or.Empty, moveError);

            Assert.That(_session.CurrentAsset, Is.SameAs(asset), "A renamed open Act should stay open.");
            Assert.That(_session.CurrentAssetPath, Is.EqualTo(TempRoot + "/MovedName.asset"));
            Assert.That(_session.AllEntries.Count, Is.EqualTo(1));
            Assert.That(_session.AllEntries[0].Name, Is.EqualTo("MovedName"));
        }

        [Test]
        public void Search_OnlyFiltersViewAndNeverClearsOpenAct()
        {
            Assert.That(_session.TryCreateNew(out var error, "SlashAttack"), Is.True, error);
            Assert.That(_session.TryCreateNew(out error, "ShieldBash"), Is.True, error);
            var openedPath = TempRoot + "/SlashAttack.asset";
            Assert.That(_session.Open(openedPath), Is.True);
            var current = _session.CurrentAsset;

            _session.SearchText = "shield";
            Assert.That(_session.VisibleEntries.Count, Is.EqualTo(1));
            Assert.That(_session.VisibleEntries[0].Name, Is.EqualTo("ShieldBash"));
            Assert.That(_session.CurrentAsset, Is.SameAs(current), "Filtering out the open Act must keep it open.");
            Assert.That(_session.CurrentAssetPath, Is.EqualTo(openedPath));

            _session.SearchText = "NO-MATCH-ANYWHERE";
            Assert.That(_session.VisibleEntries, Is.Empty);
            Assert.That(_session.CurrentAsset, Is.SameAs(current));

            _session.SearchText = string.Empty;
            Assert.That(_session.VisibleEntries.Count, Is.EqualTo(2));
        }

        [Test]
        public void RootDirectoryChange_RescansWithoutMovingExistingAssets()
        {
            Assert.That(_session.TryCreateNew(out var error, "OldRootAct"), Is.True, error);
            var oldPath = _session.CurrentAssetPath;
            var newRoot = TempRoot + "/NewRoot";

            Assert.That(_session.TrySetRootDirectory(newRoot, out error), Is.True, error);
            Assert.That(_session.RootDirectory, Is.EqualTo(newRoot));
            Assert.That(_session.AllEntries, Is.Empty);
            Assert.That(FileExists(oldPath), Is.True, "Switching root must not move or delete existing assets.");
            Assert.That(AssetDatabase.LoadAssetAtPath<ActAsset>(oldPath), Is.Not.Null);
            Assert.That(_session.CurrentAssetPath, Is.EqualTo(oldPath), "Switching root does not close the open Act.");

            Assert.That(_session.TrySetRootDirectory("NotAssets/Root", out error), Is.False);
            Assert.That(error, Is.Not.Null.And.Not.Empty);
            Assert.That(_session.RootDirectory, Is.EqualTo(newRoot));
            Assert.That(Settings.ActRootDirectory, Is.EqualTo(newRoot));

            Assert.That(_session.TryCreateNew(out error, "NewRootAct"), Is.True, error);
            Assert.That(_session.CurrentAssetPath, Does.StartWith(newRoot + "/"));
            Assert.That(FileExists(oldPath), Is.True);
        }

        [Test]
        public void PingCurrent_FindsAssetInProjectAndFailsAfterExternalDeletion()
        {
            Assert.That(_session.TryCreateNew(out var error, "PingMe"), Is.True, error);
            Assert.That(_session.PingCurrent(), Is.True);
            var path = _session.CurrentAssetPath;
            Assert.That(AssetDatabase.DeleteAsset(path), Is.True);
            Assert.That(_session.PingCurrent(), Is.False);
        }

        private static bool FileExists(string assetPath)
        {
            return System.IO.File.Exists(assetPath);
        }
    }
}
