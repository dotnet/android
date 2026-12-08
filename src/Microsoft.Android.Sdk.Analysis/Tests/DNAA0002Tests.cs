#nullable enable

using System.Threading;
using System.Threading.Tasks;
using Microsoft.Android.Sdk.Analysis;
using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;

[TestClass]
public class DNAA0002Tests
{
	[TestMethod]
	public async Task ReportsInvalidManifestAttributeArguments ()
	{
		var source = """
			using Android.App;
			using AndroidApplication = Android.App.ApplicationAttribute;

			[assembly: AndroidApplication(Label = {|#0:"App\fName"|})]

			[Activity(Label = {|#1:Labels.Invalid|}, Icon = "@mipmap/icon")]
			class MainActivity {}

			[Activity(Label = "Valid & <escaped> \t\r\n \U0001F600")]
			[Other.Activity(Label = Labels.Invalid)]
			class OtherActivity {}

			[Application(Label = null)]
			class App {}

			static class Labels
			{
				public const string Invalid = "Name" + "\f";
			}

			namespace Android.App
			{
				class ActivityAttribute : System.Attribute
				{
					public string Label { get; set; }
					public string Icon { get; set; }
				}

				class ApplicationAttribute : System.Attribute
				{
					public string Label { get; set; }
				}
			}

			namespace Other
			{
				class ActivityAttribute : System.Attribute
				{
					public string Label { get; set; }
				}
			}
			""";

		var test = new CSharpAnalyzerTest<ManifestAttributeAnalyzer, DefaultVerifier> {
			ReferenceAssemblies = CSharpVerifierHelper.DefaultReferenceAssemblies,
			TestCode = source,
			ExpectedDiagnostics = {
				DiagnosticResult.CompilerError ("DNAA0002").WithLocation (0).WithArguments ("ApplicationAttribute", "Label"),
				DiagnosticResult.CompilerError ("DNAA0002").WithLocation (1).WithArguments ("ActivityAttribute", "Label"),
			},
		};
		await test.RunAsync (CancellationToken.None);
	}
}
