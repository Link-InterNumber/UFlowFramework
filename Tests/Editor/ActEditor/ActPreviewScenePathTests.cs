using System;
using System.IO;
using NUnit.Framework;
using PowerCellStudio.Editor.Act;

namespace PowerCellStudio.Tests
{
    /// <summary>
    /// Ticket 02：专用 ACT 场景路径纯校验与规范化规则的 NUnit 测试源。
    /// 只依赖 NUnit、System 与 System.IO（测试自身用系统临时目录证明规则不访问磁盘），不依赖任何引擎/编辑器类型、
    /// 场景、设置资产或测试基类，迁入 UFlow.Tests.Editor 后即可编译运行（待 06 验证）。
    /// </summary>
    public class ActPreviewScenePathTests
    {
        private const string ProjectRoot = @"C:\Work\ThiefHero";
        private const string DefaultPath = "Assets/Res/Act/ActPreview.unity";

        [Test]
        public void DefaultScenePath_IsTheFixedProjectRelativeAssetsUnityPath()
        {
            Assert.That(ActPreviewScenePath.DefaultScenePath, Is.EqualTo(DefaultPath));
            Assert.That(ActPreviewScenePath.DefaultScenePath, Is.EqualTo("Assets/Res/Act/ActPreview.unity"));
            Assert.That(ActPreviewScenePath.DefaultScenePath, Does.StartWith("Assets/"));
            Assert.That(ActPreviewScenePath.DefaultScenePath, Does.EndWith(".unity"));
            Assert.That(ActPreviewScenePath.AssetsFolderName, Is.EqualTo("Assets"));
            Assert.That(ActPreviewScenePath.SceneExtension, Is.EqualTo(".unity"));
        }

        [Test]
        public void DefaultScenePath_IsAcceptedAndReturnedUnchanged()
        {
            AssertAccepted(ActPreviewScenePath.DefaultScenePath, DefaultPath);
        }

        [TestCase("Assets/ActPreview.unity")]
        [TestCase("Assets/Res/Act/ActPreview.unity")]
        [TestCase("Assets/Scenes/Preview/BossArena.unity")]
        [TestCase("Assets/Res/Act/Custom Stage/Chapter 1/Boss Fight.unity")]
        [TestCase("Assets/Res/Act/ActPreview.v2.unity")]
        [TestCase("Assets/Res/Act/场景预览.unity")]
        [TestCase("Assets/Res/Act/A.unity")]
        [TestCase("Assets/Res/Act/Act Preview.unity")]
        public void NormalCustomSubdirectoryPaths_AreAcceptedAndKeptAsWritten(string input)
        {
            AssertAccepted(input, input);
        }

        [Test]
        public void InternalSpacesInDirectoryAndSceneName_ArePreserved()
        {
            AssertAccepted("Assets/Res/My Scenes/Act Preview.unity", "Assets/Res/My Scenes/Act Preview.unity");
            AssertAccepted("Assets/Res/Act/Boss Fight 2.unity", "Assets/Res/Act/Boss Fight 2.unity");
        }

        [TestCase(@"Assets\Res\Act\ActPreview.unity", "Assets/Res/Act/ActPreview.unity")]
        [TestCase(@"Assets\\Res\\Act\\ActPreview.unity", "Assets/Res/Act/ActPreview.unity")]
        [TestCase("Assets//Res///Act//ActPreview.unity", "Assets/Res/Act/ActPreview.unity")]
        [TestCase("Assets/Res\\Act//ActPreview.unity", "Assets/Res/Act/ActPreview.unity")]
        [TestCase("Assets///Res/Act/ActPreview.unity///", "Assets/Res/Act/ActPreview.unity")]
        [TestCase("Assets\\Res\\Act\\ActPreview.unity\\", "Assets/Res/Act/ActPreview.unity")]
        [TestCase(@"Assets\Scenes\\My Stage//Boss.unity", "Assets/Scenes/My Stage/Boss.unity")]
        [TestCase("  Assets\\Res\\Act\\ActPreview.unity  ", "Assets/Res/Act/ActPreview.unity")]
        [TestCase("  Assets//Res/Act/ActPreview.unity/  ", "Assets/Res/Act/ActPreview.unity")]
        public void BackslashesAndRedundantSeparators_AreNormalizedToSingleForwardSlashes(string input, string expected)
        {
            AssertAccepted(input, expected);
        }

        [TestCase(@"C:\Work\ThiefHero")]
        [TestCase(@"C:\Work\ThiefHero\")]
        [TestCase("C:/Work/ThiefHero")]
        [TestCase("C:/Work/ThiefHero/")]
        [TestCase(@"C:\Work\My Game\Thief Hero")]
        [TestCase(@"D:\Projects\Other Game")]
        public void AcceptedResult_IsProjectRelativeAndLandsUnderPassedProjectRootAssets(string projectRoot)
        {
            const string input = @"Assets\\Scenes/Preview\\Boss Stage.unity";
            const string expected = "Assets/Scenes/Preview/Boss Stage.unity";

            var accepted = ActPreviewScenePath.TryNormalize(projectRoot, input, out var normalized, out var error);

            Assert.That(accepted, Is.True, "应接受合法输入；原因：" + Display(error));
            Assert.That(error, Is.Null.Or.Empty);
            Assert.That(normalized, Is.EqualTo(expected));
            Assert.That(normalized, Does.StartWith("Assets/"));
            Assert.That(normalized, Does.Not.StartWith("/"), "规范化结果不能是绝对路径。");
            Assert.That(Path.IsPathRooted(normalized), Is.False, "规范化结果必须是工程相对路径。");
            Assert.That(normalized, Does.Not.Contain(projectRoot.Replace('\\', '/').TrimEnd('/')), "结果不得带工程根前缀。");

            var projectRootFull = Path.GetFullPath(projectRoot).Replace('\\', '/').TrimEnd('/');
            var assetsRootFull = projectRootFull + "/Assets/";
            var sceneFullPath = Path.GetFullPath(Path.Combine(projectRoot, normalized.Replace('/', Path.DirectorySeparatorChar)))
                .Replace('\\', '/');
            Assert.That(sceneFullPath, Does.StartWith(assetsRootFull), "规范化结果必须仍位于传入工程根的 Assets/ 下。");
        }

        [Test]
        public void MissingProjectRootDirectoriesAndSceneFile_AreAcceptedWithoutCreatingAnything()
        {
            var missingProjectRoot = Path.Combine(
                Path.GetTempPath(),
                "ThiefHero_ActPreviewScenePath_" + Guid.NewGuid().ToString("N"));
            const string input = "Assets/Res/Act/Not/Created/Yet/Deep/Stage.unity";

            Assert.That(Directory.Exists(missingProjectRoot), Is.False, "前置条件：工程根目录尚不存在。");

            var accepted = ActPreviewScenePath.TryNormalize(missingProjectRoot, input, out var normalized, out var error);

            Assert.That(accepted, Is.True, "规则不得因工程根、目录或场景文件不存在而拒绝合法字面路径：" + Display(error));
            Assert.That(error, Is.Null.Or.Empty);
            Assert.That(normalized, Is.EqualTo(input));

            Assert.That(Directory.Exists(missingProjectRoot), Is.False, "规则不得创建工程根目录。");
            var resolvedScenePath = Path.Combine(missingProjectRoot, normalized.Replace('/', Path.DirectorySeparatorChar));
            Assert.That(File.Exists(resolvedScenePath), Is.False, "规则不得创建场景文件。");
            Assert.That(Directory.Exists(Path.GetDirectoryName(resolvedScenePath)), Is.False, "规则不得创建中间目录。");
        }

        [Test]
        public void ExistingFileAtLiteralPath_IsAcceptedWithoutInspectingAssetTypeOrContent()
        {
            var tempRoot = Path.Combine(
                Path.GetTempPath(),
                "ThiefHero_ActPreviewScenePath_" + Guid.NewGuid().ToString("N"));
            try
            {
                var sceneDirectory = Path.Combine(tempRoot, "Assets", "Res", "Act");
                Directory.CreateDirectory(sceneDirectory);
                File.WriteAllText(Path.Combine(sceneDirectory, "ActPreview.unity"), "not a unity scene asset");

                var accepted = ActPreviewScenePath.TryNormalize(
                    tempRoot,
                    "Assets/Res/Act/ActPreview.unity",
                    out var normalized,
                    out var error);

                Assert.That(
                    accepted,
                    Is.True,
                    "规则只校验字面路径，不检查文件内容、资产类型或场景是否有效（这些由 06 资产层负责）：" + Display(error));
                Assert.That(error, Is.Null.Or.Empty);
                Assert.That(normalized, Is.EqualTo("Assets/Res/Act/ActPreview.unity"));
            }
            finally
            {
                if (Directory.Exists(tempRoot))
                {
                    Directory.Delete(tempRoot, true);
                }
            }
        }

        [TestCase("")]
        [TestCase(" ")]
        [TestCase("   ")]
        [TestCase("\t")]
        [TestCase("\r\n")]
        [TestCase(" \t\r\n ")]
        public void EmptyOrWhitespaceInput_IsRejected(string input)
        {
            AssertRejected(input, "不能为空");
        }

        [Test]
        public void NullInput_IsRejected()
        {
            AssertRejected(null, "不能为空");
        }

        [TestCase("")]
        [TestCase("   ")]
        [TestCase("\t\r\n")]
        public void MissingOrWhitespaceProjectRoot_IsRejected(string projectRoot)
        {
            AssertRejected(DefaultPath, "工程根目录", projectRoot);
        }

        [Test]
        public void NullProjectRoot_IsRejected()
        {
            AssertRejected(DefaultPath, "工程根目录", null);
        }

        [TestCase("Res/Act/ActPreview.unity")]
        [TestCase("ProjectSettings/ActPreview.unity")]
        [TestCase("AssetsExtra/ActPreview.unity")]
        [TestCase("AssetsX/ActPreview.unity")]
        [TestCase("ThiefHero/Assets/Res/Act/ActPreview.unity")]
        [TestCase("~/Assets/Res/Act/ActPreview.unity")]
        public void PathNotStartingWithAssetsFolder_IsRejected(string input)
        {
            AssertRejected(input, "Assets/");
        }

        [TestCase("assets/Res/Act/ActPreview.unity")]
        [TestCase("ASSETS/Res/Act/ActPreview.unity")]
        [TestCase("assets")]
        public void AssetsFolderNameWithWrongCase_IsRejected(string input)
        {
            AssertRejected(input, "Assets/");
        }

        [TestCase("/Assets/Res/Act/ActPreview.unity")]
        [TestCase("/tmp/Assets/Res/Act/ActPreview.unity")]
        [TestCase("/")]
        [TestCase(@"\Assets\Res\Act\ActPreview.unity")]
        [TestCase(@"\\server\share\Assets\Res\Act\ActPreview.unity")]
        [TestCase("//server/share/Assets/Res/Act/ActPreview.unity")]
        public void AbsoluteOrNetworkPath_IsRejected(string input)
        {
            AssertRejected(input, "绝对路径");
        }

        [TestCase("C:/Project/Assets/Res/Act/ActPreview.unity")]
        [TestCase(@"C:\Project\Assets\Res\Act\ActPreview.unity")]
        [TestCase("C:Assets/Res/Act/ActPreview.unity")]
        [TestCase("D:/OtherProject/Assets/ActPreview.unity")]
        [TestCase("file:///C:/Project/Assets/ActPreview.unity")]
        [TestCase("Assets/Res/Act/ActPreview.unity:stream")]
        [TestCase("Assets/Res/Act/ActPreview.unity:")]
        public void AbsoluteDriveOrColonPath_IsRejected(string input)
        {
            AssertRejected(input, "驱动器");
        }

        [Test]
        public void AbsolutePathInsideTheSameProjectRoot_IsStillRejected()
        {
            var absoluteInput = Path.Combine(ProjectRoot, "Assets", "Res", "Act", "ActPreview.unity");
            AssertRejected(absoluteInput, "绝对路径");
        }

        [TestCase("Assets/Res/Act/Act<Preview>.unity")]
        [TestCase("Assets/Res/Act/Act\"Preview\".unity")]
        [TestCase("Assets/Res/Act/Act|Preview.unity")]
        [TestCase("Assets/Res/Act/Act?Preview.unity")]
        [TestCase("Assets/Res/Act/Act*Preview.unity")]
        [TestCase("Assets/Res/Act/Act\u0001Preview.unity")]
        [TestCase("Assets/Res/Act/ActPreview.unity\t.bak")]
        [TestCase("Assets/Res/Act/ActPreview.unity\n.bak")]
        public void IllegalOrControlCharacters_AreRejected(string input)
        {
            AssertRejected(input, "非法字符");
        }

        [Test]
        public void EmbeddedNullCharacter_IsRejected()
        {
            AssertRejected("Assets/Res/Act/ActPreview.unity\0.bak", "非法字符");
            AssertRejected("Assets/Res/Act/ActPreview.unity\0", "非法字符");
        }

        [TestCase("Assets/Res/../ActPreview.unity")]
        [TestCase("Assets/Res/Act/../../ActPreview.unity")]
        [TestCase("Assets/../Outside/ActPreview.unity")]
        [TestCase("Assets/Res/../../Outside/ActPreview.unity")]
        [TestCase("Assets/Res/Act/../../../Outside.unity")]
        [TestCase("Assets/Res/Act/ActPreview.unity/../../Outside.unity")]
        [TestCase(@"Assets\Res\..\ActPreview.unity")]
        [TestCase("Assets/..")]
        [TestCase("../Outside/ActPreview.unity")]
        [TestCase(@"..\Outside\ActPreview.unity")]
        [TestCase("../Assets/Res/Act/ActPreview.unity")]
        public void ParentDirectoryTraversalOrOutsideRelativePath_IsRejected(string input)
        {
            AssertRejected(input, "..");
        }

        [TestCase("Assets/./Res/Act/ActPreview.unity")]
        [TestCase("Assets/Res/./ActPreview.unity")]
        [TestCase("Assets/Res/Act/./ActPreview.unity")]
        [TestCase("Assets/Res/Act/ActPreview.unity/.")]
        [TestCase("./Assets/Res/Act/ActPreview.unity")]
        [TestCase(@".\Assets\Res\Act\ActPreview.unity")]
        [TestCase("Assets/.")]
        public void CurrentDirectoryDotSegments_AreRejected(string input)
        {
            AssertRejected(input, "相对跳转");
        }

        [TestCase("Assets/ /ActPreview.unity")]
        [TestCase("Assets/Res/   /Act/ActPreview.unity")]
        [TestCase("Assets/Res/ /ActPreview.unity")]
        public void WhitespaceOnlyDirectorySegment_IsRejectedAsEmptyDirectoryName(string input)
        {
            AssertRejected(input, "不能为空或仅空白");
        }

        [TestCase("Assets/ Res/Act/ActPreview.unity")]
        [TestCase("Assets/Res /Act/ActPreview.unity")]
        [TestCase("Assets/ Res /Act/ActPreview.unity")]
        [TestCase("Assets/Res/ Act/ActPreview.unity")]
        [TestCase("Assets/Res/Act /ActPreview.unity")]
        public void DirectorySegmentWithLeadingOrTrailingWhitespace_IsRejected(string input)
        {
            AssertRejected(input, "空白开头或结尾");
        }

        [TestCase("Assets/.hidden/ActPreview.unity")]
        [TestCase("Assets/..hidden/ActPreview.unity")]
        [TestCase("Assets/Res./ActPreview.unity")]
        [TestCase("Assets/Res/Act./ActPreview.unity")]
        [TestCase("Assets/.../ActPreview.unity")]
        public void DirectorySegmentWithLeadingOrTrailingDot_IsRejected(string input)
        {
            AssertRejected(input, "目录名不能以“.”开头或结尾");
        }

        [TestCase("Assets")]
        [TestCase("Assets/")]
        [TestCase("Assets//")]
        [TestCase("Assets///")]
        [TestCase("Assets\\")]
        [TestCase("Assets\\\\")]
        public void AssetsFolderAloneWithoutSceneFile_IsRejected(string input)
        {
            AssertRejected(input, "不能只有 Assets/");
        }

        [TestCase("Assets/Res")]
        [TestCase("Assets/Res/Act")]
        [TestCase("Assets/Res/Act/")]
        [TestCase("Assets/Res/Act//")]
        [TestCase("Assets/Res/Act/ActPreview")]
        [TestCase("Assets/Res/Act/ActPreview.scene")]
        [TestCase("Assets/Res/Act/ActPreview.unity.txt")]
        [TestCase("Assets/Res/Act/ActPreview.prefab")]
        [TestCase("Assets/Res/Act/ActPreview.UNITY")]
        [TestCase("Assets/Res/Act/ActPreview.Unity")]
        [TestCase("Assets/Res/Act/ActPreview.unity.bak")]
        [TestCase("Assets/Res/Act/ActPreview.unity~")]
        public void DirectoryWithoutSceneFileOrNonUnitySuffix_IsRejected(string input)
        {
            AssertRejected(input, ".unity");
        }

        [TestCase("Assets/.unity")]
        [TestCase("Assets/Res/Act/.unity")]
        [TestCase("Assets/Res/Act/ .unity")]
        public void SceneFileNameWithoutAStem_IsRejected(string input)
        {
            AssertRejected(input, "缺少场景文件名");
        }

        [TestCase("Assets/.ActPreview.unity")]
        [TestCase("Assets/Res/Act/.ActPreview.unity")]
        [TestCase("Assets/Res/Act/ActPreview..unity")]
        [TestCase("Assets/Res/Act/..unity")]
        public void SceneFileNameWithLeadingOrTrailingDot_IsRejected(string input)
        {
            AssertRejected(input, "场景文件名");
        }

        [TestCase("Assets/Res/Act/ActPreview .unity")]
        [TestCase("Assets/Res/Act/ ActPreview.unity")]
        [TestCase("Assets/Res/Act/ ActPreview .unity")]
        public void SceneFileNameWithWhitespaceAtTheEdgesOfTheName_IsRejected(string input)
        {
            AssertRejected(input, "场景文件名不能以空白开头或结尾");
        }

        private static void AssertAccepted(string input, string expectedNormalized, string projectRoot = ProjectRoot)
        {
            var accepted = ActPreviewScenePath.TryNormalize(projectRoot, input, out var normalized, out var error);

            Assert.That(accepted, Is.True, "应接受合法输入：" + Display(input) + "；原因：" + Display(error));
            Assert.That(error, Is.Null.Or.Empty, "合法输入不应返回错误原因：" + Display(input));
            Assert.That(normalized, Is.EqualTo(expectedNormalized), "规范化结果不符合预期：" + Display(input));
            Assert.That(normalized, Does.StartWith("Assets/"), "规范化结果必须是工程相对 Assets/ 路径：" + Display(normalized));
            Assert.That(normalized, Does.EndWith(".unity"), "规范化结果必须以 .unity 结尾：" + Display(normalized));
            Assert.That(normalized, Does.Not.Contain("\\"), "规范化结果不得包含反斜杠：" + Display(normalized));
            Assert.That(normalized, Does.Not.Contain("//"), "规范化结果不得包含冗余分隔符：" + Display(normalized));
        }

        private static void AssertRejected(string input, string expectedReasonFragment, string projectRoot = ProjectRoot)
        {
            var accepted = ActPreviewScenePath.TryNormalize(projectRoot, input, out var normalized, out var error);

            Assert.That(accepted, Is.False, "应拒绝非法输入：" + Display(input));
            Assert.That(normalized, Is.Null, "拒绝时不得返回规范化结果：" + Display(input));
            Assert.That(error, Is.Not.Null.And.Not.Empty, "拒绝时必须给出可直接显示的原因：" + Display(input));
            Assert.That(error?.Trim(), Is.EqualTo(error), "原因不应带首尾空白：" + Display(error));
            Assert.That(error != null && ContainsChinese(error), Is.True, "原因应为中文：" + Display(error));
            Assert.That(
                error,
                Does.Contain(expectedReasonFragment),
                "原因应指出具体问题（期望包含“" + expectedReasonFragment + "”）：" + Display(error));
        }

        private static bool ContainsChinese(string text)
        {
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] >= '\u4E00' && text[i] <= '\u9FFF')
                {
                    return true;
                }
            }

            return false;
        }

        private static string Display(string value)
        {
            if (value == null)
            {
                return "<null>";
            }

            return "“" + value
                .Replace("\0", "\\0")
                .Replace("\t", "\\t")
                .Replace("\r", "\\r")
                .Replace("\n", "\\n") + "”";
        }
    }
}
