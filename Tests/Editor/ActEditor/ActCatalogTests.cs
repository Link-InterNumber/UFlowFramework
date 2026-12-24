using System;
using System.IO;
using NUnit.Framework;
using PowerCellStudio.Act;
using PowerCellStudio.Editor.Act;
using UnityEditor;

namespace PowerCellStudio.Tests
{
    public class ActCatalogTests : ActEditorTestBase
    {
        internal static void EnsureFolder(string folder)
        {
            if (AssetDatabase.IsValidFolder(folder))
            {
                return;
            }

            var parent = Path.GetDirectoryName(folder).Replace('\\', '/');
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(folder));
        }

        internal static ActAsset CreateActAssetAt(string assetPath)
        {
            var folder = Path.GetDirectoryName(assetPath).Replace('\\', '/');
            EnsureFolder(folder);
            var asset = ActAsset.CreateNew();
            AssetDatabase.CreateAsset(asset, assetPath);
            return asset;
        }

        [Test]
        public void Scan_IsRecursiveSortsByNameAndIgnoresAssetsOutsideRoot()
        {
            CreateActAssetAt(TempRoot + "/zebra.asset");
            CreateActAssetAt(TempRoot + "/Nested/Bravo.asset");
            CreateActAssetAt(TempRoot + "/Nested/Deep/alpha.asset");
            var outsideFolder = "Assets/__ActCatalogOutside_" + Guid.NewGuid().ToString("N");
            CreateActAssetAt(outsideFolder + "/outside.asset");
            try
            {
                var catalog = new ActCatalog(TempRoot);
                var entries = catalog.GetAll();

                Assert.That(entries.Count, Is.EqualTo(3));
                Assert.That(entries[0].Name, Is.EqualTo("alpha"));
                Assert.That(entries[1].Name, Is.EqualTo("Bravo"));
                Assert.That(entries[2].Name, Is.EqualTo("zebra"));
                Assert.That(entries[0].AssetPath, Is.EqualTo(TempRoot + "/Nested/Deep/alpha.asset"));
                Assert.That(entries[0].RelativePath, Is.EqualTo("Nested/Deep/alpha.asset"));
                Assert.That(entries[0].Asset, Is.Not.Null);
                Assert.That(entries[0].Asset.name, Is.EqualTo("alpha"));
            }
            finally
            {
                AssetDatabase.DeleteAsset(outsideFolder);
            }
        }

        [Test]
        public void Search_IsCaseInsensitiveInMemorySubstringFilterForEmptyAndNoResult()
        {
            CreateActAssetAt(TempRoot + "/SlashAttack.asset");
            CreateActAssetAt(TempRoot + "/ShieldBash.asset");
            CreateActAssetAt(TempRoot + "/FireBall.asset");
            var catalog = new ActCatalog(TempRoot);

            Assert.That(catalog.Search(null).Count, Is.EqualTo(3));
            Assert.That(catalog.Search("").Count, Is.EqualTo(3));
            Assert.That(catalog.Search("   ").Count, Is.EqualTo(3));
            Assert.That(catalog.Search("SLASH"), Has.Count.EqualTo(1));
            Assert.That(catalog.Search("SLASH")[0].Name, Is.EqualTo("SlashAttack"));
            Assert.That(catalog.Search("sh")[0].Name, Is.EqualTo("ShieldBash"));
            Assert.That(catalog.Search("sh")[1].Name, Is.EqualTo("SlashAttack"));
            Assert.That(catalog.Search("ball"), Has.Count.EqualTo(1));
            Assert.That(catalog.Search("ball")[0].Name, Is.EqualTo("FireBall"));
            Assert.That(catalog.Search("zzz"), Is.Empty);
            Assert.That(catalog.GetAll().Count, Is.EqualTo(3), "Filtering must not mutate the cached catalog.");
        }

        [Test]
        public void Cache_RefreshesAfterExternalCreateRenameAndDeleteWithoutManualInvalidation()
        {
            var catalog = new ActCatalog(TempRoot);
            Assert.That(catalog.GetAll(), Is.Empty);

            var asset = ActAsset.CreateNew();
            var createdPath = TempRoot + "/ExternallyCreated.asset";
            AssetDatabase.CreateAsset(asset, createdPath);
            AssetDatabase.SaveAssets();

            var entries = catalog.GetAll();
            Assert.That(entries.Count, Is.EqualTo(1), "Asset creation must invalidate the cached catalog.");
            Assert.That(entries[0].Name, Is.EqualTo("ExternallyCreated"));

            var renamedPath = TempRoot + "/ExternallyRenamed.asset";
            var moveError = AssetDatabase.MoveAsset(createdPath, renamedPath);
            Assert.That(moveError, Is.Null.Or.Empty, moveError);
            entries = catalog.GetAll();
            Assert.That(entries.Count, Is.EqualTo(1), "Asset move/rename must invalidate the cached catalog.");
            Assert.That(entries[0].Name, Is.EqualTo("ExternallyRenamed"));
            Assert.That(entries[0].AssetPath, Is.EqualTo(renamedPath));

            Assert.That(AssetDatabase.DeleteAsset(renamedPath), Is.True);
            Assert.That(catalog.GetAll(), Is.Empty, "Asset deletion must invalidate the cached catalog.");
        }

        [Test]
        public void DefaultRoot_ScanFindsActsAtTheDefaultDirectory_AndIsRestoredAfterwards()
        {
            var settings = ActEditorSettings.Load(true);
            Assert.That(settings.TrySetRootDirectory(ActEditorSettings.DefaultRootDirectory, out var error), Is.True, error);
            Assert.That(settings.ActRootDirectory, Is.EqualTo("Assets/Res/Act"));
            var uniqueName = "DefaultRootScan_" + System.Guid.NewGuid().ToString("N");
            Assert.That(ActFileOperations.TryCreateNew(ActEditorSettings.DefaultRootDirectory, uniqueName, out var path, out error), Is.True, error);
            try
            {
                Assert.That(path, Does.StartWith("Assets/Res/Act/"));
                var catalog = new ActCatalog(ActEditorSettings.DefaultRootDirectory);
                var entries = catalog.GetAll();
                Assert.That(entries, Has.Some.Matches<ActCatalogEntry>(entry => entry.AssetPath == path && entry.Name == uniqueName));
                Assert.That(catalog.Search(uniqueName.ToUpperInvariant()), Has.Count.EqualTo(1));
                Assert.That(catalog.Search(uniqueName.ToUpperInvariant())[0].AssetPath, Is.EqualTo(path));

                var loaded = AssetDatabase.LoadAssetAtPath<ActAsset>(path);
                Assert.That(loaded, Is.Not.Null);
                Assert.That(loaded.tracks.Count, Is.EqualTo(1));
                Assert.That(loaded.tracks[0].nodes, Is.Empty);
            }
            finally
            {
                AssetDatabase.DeleteAsset(path);
                AssetDatabase.Refresh();
            }
        }

        [Test]
        public void GetAll_WhenConfiguredFolderDoesNotExist_ReturnsEmpty()
        {
            var catalog = new ActCatalog(TempRoot + "/Missing/Deeper");
            Assert.That(catalog.GetAll(), Is.Empty);
            Assert.That(catalog.Search("anything"), Is.Empty);
        }
    }
}
