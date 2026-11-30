using System.Xml.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace generatortests
{
	// Drives the real Kotlin `SuspendFunctions` class through class-parse, the adjuster and the generator.
	[TestClass]
	public class KotlinSuspendTests
	{
		const string Call = "global::Android.Runtime.KotlinCoroutines.CallSuspendFunctionAsync";
		const string CallNullable = "global::Android.Runtime.KotlinCoroutines.CallNullableSuspendFunctionAsync";
		const string Continuation = "global::Android.Runtime.Extensions.JavaCast<Kotlin.Coroutines.IContinuation> (__continuation)";
		const string Token = "global::System.Threading.CancellationToken cancellationToken = default";

		[TestMethod]
		public void GeneratesTaskWrappersForSuspendFunctions ()
		{
			// In a real build, `Continuation` comes from the Kotlin.StdLib reference assembly.
			var api = XDocument.Parse (KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture ("SuspendFunctions.class", "SuspendCallback.class"));
			api.Root.AddFirst (XElement.Parse (
				"<package name='kotlin.coroutines' jni-name='kotlin/coroutines'>" +
				"<interface abstract='true' deprecated='not deprecated' final='false' name='Continuation' static='false' visibility='public' jni-signature='Lkotlin/coroutines/Continuation;' />" +
				"</package>"));
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (api.ToString ()).Output;

			// The bound method that takes the Continuation is unchanged.
			Assert.Contains ("public Java.Lang.Object GetInt (int value, Kotlin.Coroutines.IContinuation _completion)", output);

			Assert.Contains ($"public global::System.Threading.Tasks.Task<int> GetIntAsync (int value, {Token})", output);
			Assert.Contains ($"return {Call}<int> (__continuation => GetInt (value, {Continuation}), cancellationToken);", output);

			Assert.Contains ($"public global::System.Threading.Tasks.Task<string> GetNullableStringAsync ({Token})", output);
			Assert.Contains ($"return {CallNullable}<string> (__continuation => GetNullableString ({Continuation}), cancellationToken);", output);

			Assert.Contains ($"public global::System.Threading.Tasks.Task<int?> GetNullableIntAsync ({Token})", output);
			Assert.Contains ($"return {CallNullable}<int?> (__continuation => GetNullableInt ({Continuation}), cancellationToken);", output);

			Assert.Contains ($"public global::System.Threading.Tasks.Task DoWorkAsync ({Token})", output);
			Assert.Contains ($"return {CallNullable}<global::Java.Lang.Object> (__continuation => DoWork ({Continuation}), cancellationToken);", output);

			// A type parameter result is not inferred.
			Assert.Contains ("public global::System.Threading.Tasks.Task<global::Java.Lang.Object> EchoAsync (Java.Lang.Object value, ", output);

			Assert.DoesNotContain ("NotSuspendAsync", output);

			// Generated names do not collide with Kotlin parameter names.
			Assert.Contains ("MergeAsync (this Xat.Bytecode.Tests.ISuspendCallback _self, bool self, int cancellationToken, global::System.Threading.CancellationToken _cancellationToken = default)", output);
			Assert.Contains ("(__continuation => _self.Merge (self, cancellationToken, ", output);
		}
	}
}
