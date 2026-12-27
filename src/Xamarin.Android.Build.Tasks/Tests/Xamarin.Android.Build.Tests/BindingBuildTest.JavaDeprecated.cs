using System.IO;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.ProjectTools;

namespace Xamarin.Android.Build.Tests
{
	public partial class BindingBuildTest : BaseTest
	{
		[TestMethod]
		public void JavaDeprecatedForRemoval ()
		{
			var proj = new XamarinAndroidBindingProject {
				AndroidJavaSources = {
					new AndroidItem.AndroidJavaSource ("Legacy.java") {
						Encoding = Encoding.ASCII,
						TextContent = () => """
							package com.example;

							@Deprecated (forRemoval = true)
							public class Legacy {
								@Deprecated (forRemoval = true, since = "2.0")
								public static int removedSum (int a, int b) {
									return a + b;
								}
							}
							""",
						Metadata = { { "Bind", "true" } },
					},
				},
			};

			using var b = CreateDllBuilder ();
			Assert.IsTrue (b.Build (proj), "Build should have succeeded.");

			var code = File.ReadAllText (b.Output.GetIntermediaryPath (Path.Combine ("generated", "src", "Com.Example.Legacy.cs")));
			Assert.Contains ("[global::System.Obsolete (@\"This API will be removed in a future version.\")]", code);
			Assert.Contains ("[global::System.Obsolete (@\"This API is deprecated since 2.0 and will be removed in a future version.\")]", code);
			Assert.DoesNotContain ("error: true", code);
		}
	}
}
