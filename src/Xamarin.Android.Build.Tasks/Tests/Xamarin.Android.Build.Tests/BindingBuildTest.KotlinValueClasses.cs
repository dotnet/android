using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.ProjectTools;

namespace Xamarin.Android.Build.Tests
{
	public partial class BindingBuildTest : BaseTest
	{
		[TestMethod]
		[DoNotParallelize] // Shares the Maven cache with the other AndroidMavenLibrary tests
		public void AndroidMavenLibrary_KotlinValueClasses ()
		{
			// androidx.compose.ui:ui-unit has `@JvmInline value class Dp(val value: Float)`
			// and functions with mangled JVM names, such as `coerceAtLeast-YgX7TsA(FF)F`.
			// ui-text uses ui-unit's `TextUnit` value class from another binding assembly.
			var path = Path.Combine ("temp", TestName);
			var unit = new XamarinAndroidBindingProject {
				ProjectName = "UiUnit",
				Jars = { CreateMavenLibrary ("androidx.compose.ui:ui-unit-android") },
			};
			// The generated value-class helpers must compile under the new unsafe rules too, which need C# preview.
			unit.SetProperty ("MemorySafetyRulesVersion", "2");
			unit.SetProperty ("LangVersion", "preview");

			var text = new XamarinAndroidBindingProject {
				ProjectName = "UiText",
				Jars = { CreateMavenLibrary ("androidx.compose.ui:ui-text-android") },
				// Only bind TextIndent; the rest of ui-text needs unrelated metadata fixes.
				MetadataXml = """
					<metadata>
					  <remove-node path="/api/package[@name!='androidx.compose.ui.text.style']" />
					  <remove-node path="/api/package[@name='androidx.compose.ui.text.style']/*[@name!='TextIndent']" />
					</metadata>
					""",
			};
			text.AddReference (unit);

			using var unitBuilder = CreateDllBuilder (Path.Combine (path, unit.ProjectName));
			using var textBuilder = CreateDllBuilder (Path.Combine (path, text.ProjectName));
			Assert.IsTrue (unitBuilder.Build (unit), "UiUnit build should have succeeded.");
			Assert.IsTrue (textBuilder.Build (text), "UiText build should have succeeded.");

			var dp = File.ReadAllText (unitBuilder.Output.GetIntermediaryPath (Path.Combine ("generated", "src", "Androidx.Compose.UI.Unit.Dp.cs")));
			Assert.Contains ("readonly partial struct Dp", dp);
			Assert.Contains ("[global::Android.Runtime.Register (\"androidx/compose/ui/unit/Dp\", DoNotGenerateAcw=true)]", dp);
			Assert.Contains ("int CompareTo (global::Androidx.Compose.UI.Unit.Dp other)", dp);
			Assert.Contains ("Dp Plus (global::Androidx.Compose.UI.Unit.Dp other)", dp);

			var dpKt = File.ReadAllText (unitBuilder.Output.GetIntermediaryPath (Path.Combine ("generated", "src", "Androidx.Compose.UI.Unit.DpKt.cs")));
			Assert.Contains ("Dp CoerceAtLeast (global::Androidx.Compose.UI.Unit.Dp obj, global::Androidx.Compose.UI.Unit.Dp minimumValue)", dpKt);
			Assert.Contains ("DpSize Lerp (global::Androidx.Compose.UI.Unit.DpSize start, global::Androidx.Compose.UI.Unit.DpSize stop, float fraction)", dpKt);

			// TextUnit comes from the UiUnit assembly.
			var textIndent = File.ReadAllText (textBuilder.Output.GetIntermediaryPath (Path.Combine ("generated", "src", "Androidx.Compose.UI.Text.Style.TextIndent.cs")));
			Assert.Contains ("global::Androidx.Compose.UI.Unit.TextUnit FirstLine", textIndent);

			static BuildItem CreateMavenLibrary (string artifact)
			{
				var item = new BuildItem ("AndroidMavenLibrary", artifact);
				item.Metadata.Add ("Version", "1.12.1");
				item.Metadata.Add ("Repository", TestEnvironment.DotNetPublicMaven);
				item.Metadata.Add ("VerifyDependencies", "false");
				return item;
			}
		}
	}
}
