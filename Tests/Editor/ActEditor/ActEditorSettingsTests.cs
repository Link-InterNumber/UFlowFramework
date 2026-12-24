using System.IO;
using NUnit.Framework;
using PowerCellStudio.Editor.Act;
using UnityEditor;
using UnityEngine;

namespace PowerCellStudio.Tests
{
    public class ActEditorSettingsTests : ActEditorTestBase
    {
        [Test]
        public void FreshSettingsInstance_DefaultsToAssetsResAct()
        {
            Assert.That(ActEditorSettings.DefaultRootDirectory, Is.EqualTo("Assets/Res/Act"));
            var fresh = ScriptableObject.CreateInstance<ActEditorSettings>();
            try
            {
                Assert.That(fresh.ActRootDirectory, Is.EqualTo("Assets/Res/Act"));
            }
            finally
            {
                Object.DestroyImmediate(fresh);
            }
        }

        [Test]
        public void ProjectSettingsAsset_ExistsAtStablePathAndLoadReturnsPersistedValue()
        {
            var loaded = ActEditorSettings.Load(true);

            Assert.That(loaded, Is.Not.Null);
            Assert.That(AssetDatabase.GetAssetPath(loaded), Is.EqualTo(ActEditorSettings.SettingsAssetPath));
            Assert.That(File.Exists(ActEditorSettings.SettingsAssetPath), Is.True);
            Assert.That(loaded.ActRootDirectory, Is.EqualTo(TempRoot));
        }

        [Test]
        public void ValidRootDirectory_IsNormalizedPersistedAndSurvivesCacheReset()
        {
            const string expected = "Assets/Res/Act Renamed/Sub";
            Assert.That(Settings.TrySetRootDirectory("  " + expected.Replace("/", "\\") + "/  ", out var error), Is.True, error);
            Assert.That(error, Is.Null.Or.Empty);
            Assert.That(Settings.ActRootDirectory, Is.EqualTo(expected));

            var assetText = File.ReadAllText(AssetDatabase.GetAssetPath(Settings));
            StringAssert.Contains(expected, assetText, "The effective root directory must be written to disk immediately.");

            var reloaded = ActEditorSettings.Load(true);
            Assert.That(reloaded.ActRootDirectory, Is.EqualTo(expected));
        }

        [Test]
        public void ValidRelativeForms_AreAcceptedAndNormalized()
        {
            Assert.That(Settings.TrySetRootDirectory("Assets\\Res\\Act\\", out var error), Is.True, error);
            Assert.That(Settings.ActRootDirectory, Is.EqualTo("Assets/Res/Act"));
            Assert.That(Settings.TrySetRootDirectory("Assets/Some Folder/With Space", out error), Is.True, error);
            Assert.That(Settings.ActRootDirectory, Is.EqualTo("Assets/Some Folder/With Space"));
        }

        [Test]
        public void InvalidRootDirectory_IsRejectedWithoutChangingEffectiveValueOrPersistedAsset()
        {
            var before = Settings.ActRootDirectory;
            var settingsPath = AssetDatabase.GetAssetPath(Settings);
            var beforeText = File.ReadAllText(settingsPath);
            var invalidInputs = new[]
            {
                null, "", "   ", "Res/Act", "Assets", "Assets/../Res/Act", "Assets/Res/../../outside",
                "/Assets/Res/Act", "C:/Users/Act", "Assets/Res/Act:stream", "Assets//Res",
                "assets/Res/Act", "Assets\\..\\Res"
            };

            foreach (var input in invalidInputs)
            {
                var accepted = Settings.TrySetRootDirectory(input, out var error);
                Assert.That(accepted, Is.False, "Should reject: " + (input ?? "<null>"));
                Assert.That(error, Is.Not.Null.And.Not.Empty, "Should explain rejection: " + (input ?? "<null>"));
                Assert.That(Settings.ActRootDirectory, Is.EqualTo(before));
            }

            Assert.That(File.ReadAllText(settingsPath), Is.EqualTo(beforeText));
        }
    }
}
