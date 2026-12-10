using System.Linq;
using System.Xml.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace generatortests
{
	// Drives the real Kotlin `FunctionTypes` class through class-parse, the adjuster and the generator.
	[TestClass]
	public class KotlinFunctionTypeTests
	{
		// In a real build, these types come from the Kotlin standard library binding.
		static readonly string KotlinStdLib =
			"<package name='java.lang' jni-name='java/lang'>" +
			"<class abstract='false' deprecated='not deprecated' extends='java.lang.Object' final='true' name='StringBuilder' static='false' visibility='public' jni-signature='Ljava/lang/StringBuilder;' />" +
			"</package>" +
			"<package name='kotlin' jni-name='kotlin'>" +
			"<class abstract='false' deprecated='not deprecated' final='true' name='Unit' static='false' visibility='public' jni-signature='Lkotlin/Unit;' />" +
			"</package>" +
			"<package name='kotlin.jvm.functions' jni-name='kotlin/jvm/functions'>" +
			string.Concat (Enumerable.Range (0, 3).Select (i => $"<interface abstract='true' deprecated='not deprecated' final='false' name='Function{i}' static='false' visibility='public' jni-signature='Lkotlin/jvm/functions/Function{i};' />")) +
			"</package>" +
			"<package name='kotlin.coroutines' jni-name='kotlin/coroutines'>" +
			"<interface abstract='true' deprecated='not deprecated' final='false' name='Continuation' static='false' visibility='public' jni-signature='Lkotlin/coroutines/Continuation;' />" +
			"<interface abstract='true' deprecated='not deprecated' final='false' name='CoroutineContext' static='false' visibility='public' jni-signature='Lkotlin/coroutines/CoroutineContext;' />" +
			"<class abstract='false' deprecated='not deprecated' final='true' name='EmptyCoroutineContext' static='false' visibility='public' jni-signature='Lkotlin/coroutines/EmptyCoroutineContext;' />" +
			"</package>" +
			"<package name='kotlin.coroutines.intrinsics' jni-name='kotlin/coroutines/intrinsics'>" +
			"<class abstract='false' deprecated='not deprecated' final='true' name='IntrinsicsKt' static='false' visibility='public' jni-signature='Lkotlin/coroutines/intrinsics/IntrinsicsKt;' />" +
			"</package>";

		const string Fn = "global::__KotlinFunctions";

		[TestMethod]
		public void GeneratesDelegateOverloads ()
		{
			var output = GenerateOutput ();

			// `Unit` return maps to `Action`.
			Assert.Contains ("public void Run (global::System.Action action)", output);
			Assert.Contains ($"this.Run ((global::Kotlin.Jvm.Functions.IFunction0) new {Fn}.Function0 (() => {{ action (); return {Fn}.Unit; }}));", output);

			// Metadata types, not erased JVM types; a nullable `String?` parameter stays `string`.
			Assert.Contains ("public string Map (int value, global::System.Func<int, string, string> transform)", output);
			Assert.Contains ($"return this.Map (value, (global::Kotlin.Jvm.Functions.IFunction2) new {Fn}.Function2 ((__p0, __p1) => {{ var __result = transform (global::Android.Runtime.Extensions.JavaCast<global::Java.Lang.Integer> (__p0).IntValue (), __p1?.ToString ()); return (global::Java.Lang.Object) __result; }}));", output);

			// The receiver is the first delegate parameter.
			Assert.Contains ("public void WithReceiver (global::System.Action<Java.Lang.StringBuilder> block)", output);

			// Suspend lambdas get a synchronous delegate on the `*Async` overload.
			Assert.Contains ("public global::System.Threading.Tasks.Task<bool> EditAsync (global::System.Func<long, bool> transform, global::System.Threading.CancellationToken cancellationToken = default)", output);
			Assert.Contains ($"return this.EditAsync ((global::Kotlin.Jvm.Functions.IFunction2) new {Fn}.Function2 ((__p0, __p1) => {{ var __result = transform (global::Android.Runtime.Extensions.JavaCast<global::Java.Lang.Long> (__p0).LongValue ()); return new global::Java.Lang.Boolean (__result); }}), cancellationToken);", output);

			// A nullable function type keeps only `IFunction0`, so `null` arguments are not ambiguous.
			Assert.DoesNotContain ("Optional (global::System.Action", output);

			// Interface instance methods get an extension method.
			Assert.Contains ("public static void Call (this Xat.Bytecode.Tests.IFunctionCallback self, global::System.Action<int> block)", output);
		}

		[TestMethod]
		public void DoesNotGenerateCollidingAbstractInterfaceDelegateOverloads ()
		{
			var output = GenerateOutput ();
			var start = output.IndexOf ("class AbstractRunner", System.StringComparison.Ordinal);
			Assert.IsTrue (start >= 0);
			var end = output.IndexOf ("\n\t}", start, System.StringComparison.Ordinal);
			Assert.IsTrue (end > start);

			// The abstract class synthesizes both interface methods, which would otherwise each add Run(Action).
			Assert.DoesNotContain ("public void Run (global::System.Action action)", output.Substring (start, end - start));
		}

		[TestMethod]
		public void QualifiesCallsWhenParameterShadowsMethodName ()
		{
			var output = GenerateOutput ();

			Assert.Contains ("this.Invoke ((global::Kotlin.Jvm.Functions.IFunction0)", output);
			Assert.Contains ("Xat.Bytecode.Tests.FunctionTypesKt.TopLevel ((global::Kotlin.Jvm.Functions.IFunction0)", output);
		}

		[TestMethod]
		public void SupportsUnitAsFunctionParameter ()
		{
			var output = GenerateOutput ();

			Assert.Contains ("public string UnitArgument (global::System.Func<global::Kotlin.Unit, string> block)", output);
			Assert.Contains ("JavaCast<global::Kotlin.Unit> (__p0)", output);
		}

		[TestMethod]
		public void GeneratesAsyncSuspendLambdaOverloads ()
		{
			var api = XDocument.Parse (KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture ("AsyncLambdas.class"));
			api.Root.AddFirst (XElement.Parse ("<x>" + KotlinStdLib + "</x>").Elements ());
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (api.ToString ()).Output;

			Assert.Contains ("MapAsync (global::System.Func<int, global::System.Threading.CancellationToken, global::System.Threading.Tasks.Task<string>> block,", output);
			Assert.Contains ("RunAsync (global::System.Func<global::System.Threading.CancellationToken, global::System.Threading.Tasks.Task> block,", output);
			Assert.Contains ("InvokeSuspend (global::Android.Runtime.Extensions.JavaCast<global::Kotlin.Coroutines.IContinuation> (__p1), async __cancellationToken =>", output);
			Assert.Contains ("await block (global::Android.Runtime.Extensions.JavaCast<global::Java.Lang.Integer> (__p0).IntValue (), __cancellationToken).ConfigureAwait (false)", output);
			// Existing one-argument synchronous lambdas keep their overload.
			Assert.Contains ("MapAsync (global::System.Func<int, string> block,", output);
			Assert.Contains ("RunAsync (global::System.Action block,", output);
		}

		static string GenerateOutput ()
		{
			var api = XDocument.Parse (KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture (
				"FunctionTypes.class", "FunctionCallback.class", "RegularRunner.class", "SuspendRunner.class", "AbstractRunner.class", "FunctionTypesKt.class"));
			api.Root.AddFirst (XElement.Parse ("<x>" + KotlinStdLib + "</x>").Elements ());
			return KotlinInlineClassEndToEndTests.GenerateCSharp (api.ToString ()).Output;
		}
	}
}
