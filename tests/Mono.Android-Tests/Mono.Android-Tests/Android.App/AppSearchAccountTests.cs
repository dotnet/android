#nullable enable

using System.Runtime.Versioning;

using Android.App.AppSearch;
using Android.OS;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Android.AppTests;

[TestClass]
[TestCategory ("HandwrittenJniBindings")]
public class AppSearchAccountTests
{
	[TestMethod]
	[SupportedOSPlatform ("android37.0")]
	[TestCategory ("AppSearchAccount")]
	public void BuilderBuildReturnsAccountData ()
	{
		const int appSearchAccountApiLevel = 37;
		if ((int) Build.VERSION.SdkInt < appSearchAccountApiLevel)
			Assert.Inconclusive ($"AppSearchAccount requires API {appSearchAccountApiLevel}.");

		using var builder = new AppSearchAccount.Builder ("namespace", "id");
		builder.SetAccountId ("account-id");
		builder.SetAccountName ("account-name");
		builder.SetAccountType ("account-type");

		using var document = builder.Build ();

		Assert.AreEqual ("namespace", document.Namespace);
		Assert.AreEqual ("id", document.Id);

		using var account = new AppSearchAccount (document);
		Assert.AreEqual ("account-id", account.AccountId);
		Assert.AreEqual ("account-name", account.AccountName);
		Assert.AreEqual ("account-type", account.AccountType);
	}
}
