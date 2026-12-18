using System.IO;
using System.Linq;
using System.Xml.Linq;
using generator.SourceWriters;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MonoDroid.Generation;

namespace generatortests
{
	// Drives the real Kotlin `SuspendFunctions` class through class-parse, the adjuster and the generator.
	[TestClass]
	public class KotlinSuspendTests
	{
		const string Call = "global::__KotlinCoroutines.InvokeAsync";
		const string Token = "global::System.Threading.CancellationToken cancellationToken = default";

		// In a real build, these types come from the Kotlin standard library binding.
		internal const string KotlinStdLib =
			"<package name='kotlin.coroutines' jni-name='kotlin/coroutines'>" +
			"<interface abstract='true' deprecated='not deprecated' final='false' name='Continuation' static='false' visibility='public' jni-signature='Lkotlin/coroutines/Continuation;' />" +
			"<interface abstract='true' deprecated='not deprecated' final='false' name='CoroutineContext' static='false' visibility='public' jni-signature='Lkotlin/coroutines/CoroutineContext;' />" +
			"<class abstract='false' deprecated='not deprecated' final='true' name='EmptyCoroutineContext' static='false' visibility='public' jni-signature='Lkotlin/coroutines/EmptyCoroutineContext;' />" +
			"</package>" +
			"<package name='kotlin.coroutines.intrinsics' jni-name='kotlin/coroutines/intrinsics'>" +
			"<class abstract='false' deprecated='not deprecated' final='true' name='IntrinsicsKt' static='false' visibility='public' jni-signature='Lkotlin/coroutines/intrinsics/IntrinsicsKt;' />" +
			"</package>";

		[TestMethod]
		public void GeneratesTaskWrappersForSuspendFunctions ()
		{
			var api = XDocument.Parse (KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture ("SuspendFunctions.class", "SuspendCallback.class"));
			api.Root.AddFirst (XElement.Parse ("<x>" + KotlinStdLib + "</x>").Elements ());
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (api.ToString (), useGlobal: true).Output;

			// The bound method that takes the Continuation is unchanged.
			Assert.Contains ("public global::Java.Lang.Object GetInt (int value, global::Kotlin.Coroutines.IContinuation _completion)", output);

			Assert.Contains ($"public global::System.Threading.Tasks.Task<int> GetIntAsync (int value, {Token})", output);
			Assert.Contains ($"return {Call}<int> (__continuation => GetInt (value, __continuation), __value => global::Android.Runtime.Extensions.JavaCast<global::Java.Lang.Integer> (__value).IntValue (), cancellationToken);", output);

			Assert.Contains ($"public global::System.Threading.Tasks.Task<string> GetNullableStringAsync ({Token})", output);
			Assert.Contains ("__value => __value?.ToString ()", output);

			Assert.Contains ($"public global::System.Threading.Tasks.Task<int?> GetNullableIntAsync ({Token})", output);
			Assert.Contains ("__value => global::Android.Runtime.Extensions.JavaCast<global::Java.Lang.Integer> (__value)?.IntValue ()", output);

			Assert.Contains ($"public global::System.Threading.Tasks.Task DoWorkAsync ({Token})", output);
			Assert.Contains ($"return {Call} (__continuation => DoWork (__continuation), cancellationToken);", output);

			// A type parameter result is not inferred.
			Assert.Contains ("public global::System.Threading.Tasks.Task<global::Java.Lang.Object> EchoAsync (global::Java.Lang.Object value, ", output);

			Assert.DoesNotContain ("NotSuspendAsync", output);

			// Generated names do not collide with Kotlin parameter names.
			Assert.Contains ("MergeAsync (this global::Xat.Bytecode.Tests.ISuspendCallback _self, bool self, int cancellationToken, global::System.Threading.CancellationToken _cancellationToken = default)", output);
			Assert.Contains ("(__continuation => _self.Merge (self, cancellationToken, __continuation), ", output);
		}

		[TestMethod]
		public void UsesKotlinxJobWhenAvailable ()
		{
			string Generate (string extraApi, bool usesSuspendLambdas = false)
			{
				var opt = new CodeGenerationOptions ();
				foreach (var gen in XmlApiImporter.Parse (XDocument.Parse ("<api>" + KotlinStdLib + extraApi + "</api>"), opt))
					opt.SymbolTable.AddType (gen);
				opt.UsesKotlinSuspendLambdas = usesSuspendLambdas;
				Assert.IsTrue (KotlinCoroutinesHelper.IsSupported (opt));

				var dir = Path.Combine (Path.GetTempPath (), Path.GetRandomFileName ());
				try {
					KotlinCoroutinesHelper.Generate (opt, new GenerationInfo (dir, "", "MyAssembly"));
					return File.ReadAllText (Path.Combine (dir, "__KotlinCoroutines__.cs"));
				} finally {
					Directory.Delete (dir, recursive: true);
				}
			}

			var without_kotlinx = Generate ("");
			Assert.Contains ("public global::Kotlin.Coroutines.ICoroutineContext Context => global::Kotlin.Coroutines.EmptyCoroutineContext.Instance;", without_kotlinx);
			Assert.DoesNotContain ("Job", without_kotlinx);

			var with_kotlinx = Generate (
				"<package name='kotlinx.coroutines' jni-name='kotlinx/coroutines'>" +
				"<interface abstract='true' deprecated='not deprecated' final='false' name='Job' static='false' visibility='public' jni-signature='Lkotlinx/coroutines/Job;' />" +
				"<class abstract='false' deprecated='not deprecated' final='true' name='JobKt' static='false' visibility='public' jni-signature='Lkotlinx/coroutines/JobKt;' />" +
				"</package>");
			Assert.Contains ("readonly global::Kotlinx.Coroutines.IJob job = global::Kotlinx.Coroutines.JobKt.Job (null);", with_kotlinx);
			Assert.Contains ("public global::Kotlin.Coroutines.ICoroutineContext Context => job;", with_kotlinx);
			Assert.Contains ("job.Cancel (null);", with_kotlinx);

			var with_async_lambdas = Generate (
				"<package name='kotlin' jni-name='kotlin'>" +
				"<class abstract='false' deprecated='not deprecated' final='true' name='Unit' static='false' visibility='public' jni-signature='Lkotlin/Unit;' />" +
				"</package>" +
				"<package name='kotlin.jvm.functions' jni-name='kotlin/jvm/functions'>" +
				"<interface abstract='true' deprecated='not deprecated' final='false' name='Function1' static='false' visibility='public' jni-signature='Lkotlin/jvm/functions/Function1;' />" +
				"</package>" +
				"<package name='kotlinx.coroutines' jni-name='kotlinx/coroutines'>" +
				"<interface abstract='true' deprecated='not deprecated' final='false' name='Job' static='false' visibility='public' jni-signature='Lkotlinx/coroutines/Job;' />" +
				"<class abstract='false' deprecated='not deprecated' final='true' name='JobKt' static='false' visibility='public' jni-signature='Lkotlinx/coroutines/JobKt;' />" +
				"<interface abstract='true' deprecated='not deprecated' final='false' name='CompletableJob' static='false' visibility='public' jni-signature='Lkotlinx/coroutines/CompletableJob;' />" +
				"<interface abstract='true' deprecated='not deprecated' final='false' name='DisposableHandle' static='false' visibility='public' jni-signature='Lkotlinx/coroutines/DisposableHandle;' />" +
				"</package>",
				usesSuspendLambdas: true);
			Assert.DoesNotContain ("InvokeOnCompletion (true, true,", with_async_lambdas);
			Assert.Contains ("childJob = global::Kotlinx.Coroutines.JobKt.Job (parentJob);", with_async_lambdas);
			Assert.Contains ("InvokeOnCompletion (handler)", with_async_lambdas);
			Assert.Contains ("childJob?.Complete ();", with_async_lambdas);
			Assert.Contains ("cancellationTask = cancellation.CancelAsync ();", with_async_lambdas);
			var normalized = string.Join ("\n", with_async_lambdas.Split ('\n').Select (line => line.Trim ()));
			Assert.Contains ("""
				try {
				continuation.ResumeWith (result);
				} finally {
				try {
				await pendingCancellation.ConfigureAwait (false);
				} finally {
				cancellation.Dispose ();
				}
				}
				""".ReplaceLineEndings ("\n"), normalized);
		}
	}
}
