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

		[TestMethod]
		public void GeneratesAsyncImplementationBaseForSuspendInterfaces ()
		{
			var api = XDocument.Parse (KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture ("SuspendSource.class", "DerivedSuspendSource.class", "AsyncNamedSource.class"));
			api.Root.AddFirst (XElement.Parse ("<x>" + KotlinStdLib +
				"<package name='kotlin' jni-name='kotlin'><class abstract='false' deprecated='not deprecated' final='true' name='Unit' static='false' visibility='public' jni-signature='Lkotlin/Unit;' /></package></x>").Elements ());
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (api.ToString (), nullableReferenceTypes: true).Output;

			Assert.Contains ("public abstract partial class ISuspendSourceAsync : global::Java.Lang.Object, Xat.Bytecode.Tests.ISuspendSource", output);
			Assert.Contains ($"public abstract global::System.Threading.Tasks.Task<string?> LoadAsync (string id, {Token});", output);
			Assert.Contains ("Java.Lang.Object? Xat.Bytecode.Tests.ISuspendSource.Load (string id, Kotlin.Coroutines.IContinuation p1)", output);
			Assert.Contains ("global::__KotlinCoroutines.InvokeSuspend (p1, async cancellationToken => { var __result = await this.LoadAsync (id, cancellationToken).ConfigureAwait (false); return (global::Java.Lang.Object?) __result; });", output);
			Assert.Contains ("Task<int> CountAsync (int cancellationToken, global::System.Threading.CancellationToken _cancellationToken = default)", output);
			Assert.Contains ("await this.SaveAsync (cancellationToken).ConfigureAwait (false); return global::Kotlin.Unit.Instance;", output);
			Assert.Contains ("public abstract string Label {", output);
			Assert.Contains ("public abstract void Reset ();", output);
			// The callback copies arrays back to Java before the Task runs, so these methods stay unadapted.
			Assert.Contains ("public abstract Java.Lang.Object? Read (byte[] buffer, Kotlin.Coroutines.IContinuation p1);", output);
			Assert.DoesNotContain ("abstract global::System.Threading.Tasks.Task<int> ReadAsync", output);
			Assert.Contains ("public override abstract string ToString ();", output);
			Assert.Contains ("public abstract partial class IDerivedSuspendSourceAsync", output);
			Assert.Contains ("Task<bool> ReadyAsync", output);
			Assert.AreEqual (2, output.Split ("public abstract global::System.Threading.Tasks.Task<string?> LoadAsync").Length - 1);
			Assert.AreEqual (2, output.Split ("Xat.Bytecode.Tests.ISuspendSource.Load (").Length - 1);
			Assert.Contains ("Xat.Bytecode.Tests.IDerivedSuspendSource.Load (", output);
			Assert.Contains ("public abstract Java.Lang.Object? Load (string id, Kotlin.Coroutines.IContinuation p1);", output);
			// JNI registration stays on the interface, including the continuation parameter.
			Assert.Contains ("[Register (\"load\", \"(Ljava/lang/String;Lkotlin/coroutines/Continuation;)Ljava/lang/Object;\"", output);
		}

		[TestMethod]
		public void HandlesSuspendInterfaceNameAndDefaultMethodConflicts ()
		{
			var api = XDocument.Parse (KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture (
				"WorkerMethods.class", "Worker.class", "ReservedMethodName.class", "SuspendRoot.class", "SuspendLeft.class", "SuspendMiddle.class",
				"SuspendRight.class", "SuspendDiamond.class"));
			api.Root.AddFirst (XElement.Parse ("<x>" + KotlinStdLib +
				"<package name='kotlin' jni-name='kotlin'><class abstract='false' deprecated='not deprecated' final='true' name='Unit' static='false' visibility='public' jni-signature='Lkotlin/Unit;' /></package></x>").Elements ());

			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (api.ToString ()).Output;
			Assert.DoesNotContain ("public abstract partial class IWorkerAsync", output);
			Assert.DoesNotContain ("public abstract partial class IReservedMethodNameAsync", output);

			var right = api.Descendants ("interface").Single (e => (string) e.Attribute ("name") == "SuspendMiddle");
			foreach (var method in right.Elements ("method").Where (e => (string) e.Attribute ("name") is "load" or "reset"))
				method.SetAttributeValue ("abstract", "false");

			var withDefaultInterfaceMethods = KotlinInlineClassEndToEndTests.GenerateCSharp (api.ToString (), defaultInterfaceMethods: true).Output;
			var diamond = GetGeneratedType (withDefaultInterfaceMethods, "ISuspendDiamondAsync");
			Assert.DoesNotContain ("LoadAsync", diamond);
			Assert.DoesNotContain ("Reset", diamond);

			var withoutDefaultInterfaceMethods = KotlinInlineClassEndToEndTests.GenerateCSharp (api.ToString ()).Output;
			diamond = GetGeneratedType (withoutDefaultInterfaceMethods, "ISuspendDiamondAsync");
			Assert.Contains ("LoadAsync", diamond);
			Assert.Contains ("Reset", diamond);
		}

		[TestMethod]
		public void SkipsAsyncBaseWhenMappedNamespaceContainsCompatibilityType ()
		{
			var api = XDocument.Parse (KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture ("SuspendSource.class"));
			api.Root.AddFirst (XElement.Parse ("<x>" + KotlinStdLib +
				"<package name='kotlin' jni-name='kotlin'><class abstract='false' deprecated='not deprecated' final='true' name='Unit' static='false' visibility='public' jni-signature='Lkotlin/Unit;' /></package></x>").Elements ());
			api.Root.Add (XElement.Parse ("""
				<package name='com.example' managedName='Xat.Bytecode.Tests' jni-name='com/example'>
				  <interface abstract='false' deprecated='not deprecated' final='false' name='ISuspendSourceAsync' static='false' visibility='public' jni-signature='Lcom/example/ISuspendSourceAsync;'>
				    <method abstract='false' deprecated='not deprecated' final='false' name='create' jni-signature='()V' return='void' jni-return='V' static='true' synchronized='false' synthetic='false' visibility='public' />
				  </interface>
				</package>
				"""));

			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (api.ToString ()).Output;

			Assert.DoesNotContain ("public abstract partial class ISuspendSourceAsync", output);
		}

		[TestMethod]
		public void DoesNotGenerateAsyncBaseForSealedSuspendInterface ()
		{
			var api = XDocument.Parse (KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture ("SuspendSource.class"));
			var iface = api.Descendants ("interface").Single (e => (string) e.Attribute ("name") == "SuspendSource");
			iface.SetAttributeValue ("sealed", "true");
			api.Root.AddFirst (XElement.Parse ("<x>" + KotlinStdLib +
				"<package name='kotlin' jni-name='kotlin'><class abstract='false' deprecated='not deprecated' final='true' name='Unit' static='false' visibility='public' jni-signature='Lkotlin/Unit;' /></package></x>").Elements ());

			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (api.ToString ()).Output;

			Assert.Contains ("public partial interface ISuspendSource", output);
			Assert.DoesNotContain ("public abstract partial class ISuspendSourceAsync", output);
		}

		[TestMethod]
		public void SkipsAsyncBaseWhenJavaMethodSignaturesDifferOnlyByReturnType ()
		{
			var api = XDocument.Parse (KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture ("SuspendSource.class"));
			api.Root.AddFirst (XElement.Parse ("<x>" + KotlinStdLib +
				"<package name='kotlin' jni-name='kotlin'><class abstract='false' deprecated='not deprecated' final='true' name='Unit' static='false' visibility='public' jni-signature='Lkotlin/Unit;' /></package></x>").Elements ());
			var iface = api.Descendants ("interface").Single (e => (string) e.Attribute ("name") == "SuspendSource");
			var load = iface.Elements ("method").Single (e => (string) e.Attribute ("name") == "load");
			var bridge = new XElement (load);
			bridge.SetAttributeValue ("return", "java.lang.String");
			bridge.SetAttributeValue ("jni-return", "Ljava/lang/String;");
			bridge.SetAttributeValue ("jni-signature", "(Ljava/lang/String;Lkotlin/coroutines/Continuation;)Ljava/lang/String;");
			iface.Add (bridge);

			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (api.ToString ()).Output;

			Assert.DoesNotContain ("public abstract partial class ISuspendSourceAsync", output);
		}

		[TestMethod]
		public void DisablesCS0809ForDeprecatedJavaObjectOverride ()
		{
			var api = XDocument.Parse (KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture (
				"WorkerContainer.class", "WorkerContainer$Worker.class"));
			api.Root.AddFirst (XElement.Parse ("<x>" + KotlinStdLib +
				"<package name='kotlin' jni-name='kotlin'><class abstract='false' deprecated='not deprecated' final='true' name='Unit' static='false' visibility='public' jni-signature='Lkotlin/Unit;' /></package></x>").Elements ());
			var container = api.Descendants ("class").Single (e => (string) e.Attribute ("name") == "WorkerContainer");
			container.Elements ("method").Single (e => (string) e.Attribute ("name") == "iWorkerAsync").Remove ();
			var iface = api.Descendants ("interface").Single (e => (string) e.Attribute ("name") == "WorkerContainer.Worker");
			iface.Add (XElement.Parse ("""
				<method abstract='true' deprecated='deprecated' final='false' name='toString' managedName='ToString' jni-signature='()Ljava/lang/String;' return='java.lang.String' jni-return='Ljava/lang/String;' static='false' synchronized='false' synthetic='false' visibility='public' />
				"""));

			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (api.ToString ()).Output;
			var helper = GetGeneratedType (output, "IWorkerAsync");

			Assert.Contains ("public override abstract string ToString ();", helper);
			Assert.Contains ("[global::System.Obsolete", helper);
			Assert.Contains ("#pragma warning disable 0809", output);
		}

		[TestMethod]
		[DataRow ("(load")]
		[DataRow (")load")]
		public void SkipsAsyncBaseWhenJavaMethodNameCannotBeEmittedInSource (string javaName)
		{
			var api = XDocument.Parse (KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture ("SuspendSource.class"));
			api.Root.AddFirst (XElement.Parse ("<x>" + KotlinStdLib +
				"<package name='kotlin' jni-name='kotlin'><class abstract='false' deprecated='not deprecated' final='true' name='Unit' static='false' visibility='public' jni-signature='Lkotlin/Unit;' /></package></x>").Elements ());
			var load = api.Descendants ("interface").Single (e => (string) e.Attribute ("name") == "SuspendSource")
				.Elements ("method").Single (e => (string) e.Attribute ("name") == "load");
			load.SetAttributeValue ("name", javaName);
			load.SetAttributeValue ("managedName", "Load");

			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (api.ToString ()).Output;

			Assert.Contains ("public partial interface ISuspendSource", output);
			Assert.DoesNotContain ("public abstract partial class ISuspendSourceAsync", output);
		}

		[TestMethod]
		public void LeavesInheritedSuspendSignatureUnadaptedWhenOneDeclarationIsIneligible ()
		{
			var api = XDocument.Parse (KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture ("SuspendSource.class", "DerivedSuspendSource.class"));
			api.Root.AddFirst (XElement.Parse ("<x>" + KotlinStdLib +
				"<package name='kotlin' jni-name='kotlin'><class abstract='false' deprecated='not deprecated' final='true' name='Unit' static='false' visibility='public' jni-signature='Lkotlin/Unit;' /></package></x>").Elements ());
			var method = api.Descendants ("interface").Single (e => (string) e.Attribute ("name") == "DerivedSuspendSource")
				.Elements ("method").Single (e => (string) e.Attribute ("name") == "load");
			method.SetAttributeValue ("generateAsyncWrapper", "true");

			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (api.ToString ()).Output;
			var derived = GetGeneratedType (output, "IDerivedSuspendSourceAsync");

			Assert.Contains ("public abstract Java.Lang.Object Load (string id, Kotlin.Coroutines.IContinuation", derived);
			Assert.DoesNotContain ("LoadAsync", derived);
		}

		[TestMethod]
		public void SkipsNestedAsyncBaseWhenItCollidesWithItsContainingType ()
		{
			var api = XDocument.Parse (KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture (
				"ISourceAsync.class", "ISourceAsync$Source.class",
				"IOuterSourceAsync.class", "IOuterSourceAsync$Outer.class", "IOuterSourceAsync$Outer$Source.class",
				"WorkerContainer.class", "WorkerContainer$Worker.class",
				"SuspendWorkerMethodContainer.class", "SuspendWorkerMethodContainer$Worker.class",
				"SuspendWorkerMethodContract.class", "SuspendWorkerInheritedMethodContainer.class", "SuspendWorkerInheritedMethodContainer$Worker.class",
				"SuspendWorkerCompanionContainer.class", "SuspendWorkerCompanionContainer$Companion.class", "SuspendWorkerCompanionContainer$Worker.class"));
			api.Root.AddFirst (XElement.Parse ("<x>" + KotlinStdLib +
				"<package name='kotlin' jni-name='kotlin'><class abstract='false' deprecated='not deprecated' final='true' name='Unit' static='false' visibility='public' jni-signature='Lkotlin/Unit;' /></package></x>").Elements ());

			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (api.ToString ()).Output;

			Assert.Contains ("public sealed partial class ISourceAsync", output);
			Assert.Contains ("public partial interface ISource", output);
			Assert.Contains ("LoadAsync (", output);
			Assert.DoesNotContain ("public abstract partial class ISourceAsync", output);
			Assert.Contains ("public sealed partial class IOuterSourceAsync", output);
			Assert.Contains ("public partial interface IOuterSource", output);
			Assert.DoesNotContain ("public abstract partial class IOuterSourceAsync", output);
			Assert.DoesNotContain ("public abstract partial class IWorkerAsync : global::Java.Lang.Object, Xat.Bytecode.Tests.WorkerContainer.IWorker", output);
			Assert.Contains ("public abstract partial class IWorkerAsync : global::Java.Lang.Object, Xat.Bytecode.Tests.SuspendWorkerMethodContainer.IWorker", output);
			Assert.DoesNotContain ("public abstract partial class IWorkerAsync : global::Java.Lang.Object, Xat.Bytecode.Tests.SuspendWorkerInheritedMethodContainer.IWorker", output);
			Assert.DoesNotContain ("public abstract partial class IWorkerAsync : global::Java.Lang.Object, Xat.Bytecode.Tests.SuspendWorkerCompanionContainer.IWorker", output);
		}

		[TestMethod]
		[DataRow (false)]
		[DataRow (true)]
		public void SkipsNestedAsyncBaseWhenItCollidesWithNestedAlternativeType (bool unnest)
		{
			var api = XDocument.Parse (KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture (
				"WorkerContainer.class", "WorkerContainer$Worker.class"));
			api.Root.AddFirst (XElement.Parse ("<x>" + KotlinStdLib +
				"<package name='kotlin' jni-name='kotlin'><class abstract='false' deprecated='not deprecated' final='true' name='Unit' static='false' visibility='public' jni-signature='Lkotlin/Unit;' /></package></x>").Elements ());

			var container = api.Descendants ("class").Single (e => (string) e.Attribute ("name") == "WorkerContainer");
			container.Elements ("method").Single (e => (string) e.Attribute ("name") == "iWorkerAsync").Remove ();
			var source = api.Descendants ("interface").Single (e => (string) e.Attribute ("name") == "WorkerContainer.Worker");
			source.SetAttributeValue ("name", "WorkerContainer.Source");
			source.SetAttributeValue ("jni-signature", "Lxat/bytecode/tests/WorkerContainer$Source;");
			source.SetAttributeValue ("unnest", unnest ? "true" : "false");

			var alternative = XElement.Parse ("""
				<interface abstract='true' deprecated='not deprecated' final='false' name='WorkerContainer.IISourceAsync' static='false' visibility='public' jni-signature='Lxat/bytecode/tests/WorkerContainer$IISourceAsync;'>
				  <method abstract='false' deprecated='not deprecated' final='false' name='create' jni-signature='()V' return='void' jni-return='V' static='true' synchronized='false' synthetic='false' visibility='public' />
				</interface>
				""");
			alternative.SetAttributeValue ("unnest", unnest ? "true" : "false");
			api.Descendants ("package").Single (e => (string) e.Attribute ("name") == "xat.bytecode.tests").Add (alternative);

			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (api.ToString ()).Output;

			Assert.Contains ("public abstract class ISourceAsync : Java.Lang.Object", output);
			Assert.DoesNotContain ("public abstract partial class ISourceAsync : global::Java.Lang.Object, ", output);
		}

		[TestMethod]
		[DataRow ("method")]
		[DataRow ("property")]
		public void AccountsForJavaFutureWrappersWhenCheckingNestedAsyncBaseNames (string memberKind)
		{
			var api = XDocument.Parse (KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture (
				"WorkerContainer.class", "WorkerContainer$Worker.class"));
			api.Root.AddFirst (XElement.Parse ("<x>" + KotlinStdLib + "</x>").Elements ());
			var container = api.Descendants ("class").Single (e => (string) e.Attribute ("name") == "WorkerContainer");
			container.Elements ("method").Single (e => (string) e.Attribute ("name") == "iWorkerAsync").Remove ();
			var name = memberKind == "method" ? "iWorker" : "getIWorker";
			container.Add (XElement.Parse ($"""
				<method abstract='false' deprecated='not deprecated' final='false' name='{name}' managedName='{(memberKind == "method" ? "IWorker" : "GetIWorker")}' jni-signature='()Ljava/util/concurrent/CompletableFuture;' return='java.util.concurrent.CompletableFuture&lt;java.lang.String&gt;' jni-return='Ljava/util/concurrent/CompletableFuture;' static='false' synchronized='false' synthetic='false' visibility='public' />
				"""));

			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (api.ToString (), addReferences: JavaFutureTests.AddFutures).Output;

			if (memberKind == "method") {
				Assert.Contains ("InvokeIWorkerAsync (", output);
				Assert.Contains ("public abstract partial class IWorkerAsync : global::Java.Lang.Object, Xat.Bytecode.Tests.WorkerContainer.IWorker", output);
			} else {
				Assert.Contains ("IWorkerAsync (", output);
				Assert.DoesNotContain ("public abstract partial class IWorkerAsync : global::Java.Lang.Object, Xat.Bytecode.Tests.WorkerContainer.IWorker", output);
			}
		}

		[TestMethod]
		public void SkipsAsyncBaseWhenItCollidesWithGeneratedSiblingType ()
		{
			var api = XDocument.Parse (KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture ("SuspendSource.class"));
			api.Root.AddFirst (XElement.Parse ("<x>" + KotlinStdLib + "</x>").Elements ());
			api.Descendants ("package").Single (e => (string) e.Attribute ("name") == "xat.bytecode.tests").Add (XElement.Parse ("""
				<interface abstract='true' deprecated='not deprecated' final='false' name='IISuspendSourceAsync' static='false' visibility='public' jni-signature='Lxat/bytecode/tests/IISuspendSourceAsync;'>
				  <field deprecated='not deprecated' final='true' name='MARKER' jni-signature='I' static='true' transient='false' type='int' value='1' visibility='public' volatile='false' />
				  <method abstract='false' deprecated='not deprecated' final='true' name='create' jni-signature='()V' return='void' jni-return='V' static='true' synchronized='false' synthetic='false' visibility='public' />
				</interface>
				"""));

			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (api.ToString ()).Output;

			Assert.Contains ("public abstract class ISuspendSourceAsync", output);
			Assert.DoesNotContain ("public abstract partial class ISuspendSourceAsync : global::Java.Lang.Object, Xat.Bytecode.Tests.ISuspendSource", output);
		}

		[TestMethod]
		public void PreservesMembersFromPublicBasesOfInaccessibleInterfaces ()
		{
			var api = XDocument.Parse (KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture (
				"PublicSuspendResult.class", "HiddenSuspendResult.class", "SuspendResultLeaf.class"));
			api.Root.AddFirst (XElement.Parse ("<x>" + KotlinStdLib + "</x>").Elements ());
			var hidden = api.Descendants ("interface").Single (e => (string) e.Attribute ("name") == "HiddenSuspendResult");
			hidden.SetAttributeValue ("visibility", "package");
			Assert.AreNotEqual ("public", (string) hidden.Attribute ("visibility"));

			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (api.ToString ()).Output;
			var generated = GetGeneratedType (output, "ISuspendResultLeafAsync");

			Assert.Contains ("ISuspendResultLeaf :", output);
			Assert.Contains ("IPublicSuspendResult", output);
			Assert.Contains ("public abstract partial class ISuspendResultLeafAsync : global::Java.Lang.Object, Xat.Bytecode.Tests.ISuspendResultLeaf, Xat.Bytecode.Tests.IPublicSuspendResult", generated);
			Assert.Contains ("public abstract void OnResult (string value);", generated);
		}

		[TestMethod]
		public void RetainsGenericAncestryThroughInaccessibleInterfaces ()
		{
			var api = XDocument.Parse (KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture (
				"GenericSuspendResult.class", "HiddenGenericSuspendResult.class", "SuspendGenericResultLeaf.class"));
			api.Root.AddFirst (XElement.Parse ("<x>" + KotlinStdLib + "</x>").Elements ());
			var hidden = api.Descendants ("interface").Single (e => (string) e.Attribute ("name") == "HiddenGenericSuspendResult");
			hidden.SetAttributeValue ("visibility", "package");
			Assert.AreNotEqual ("public", (string) hidden.Attribute ("visibility"));

			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (api.ToString ()).Output;

			Assert.Contains ("ISuspendGenericResultLeaf : Xat.Bytecode.Tests.IGenericSuspendResult", output);
			Assert.DoesNotContain ("public abstract partial class ISuspendGenericResultLeafAsync", output);
		}

		[TestMethod]
		public void MarksNestedSuspendHelperAsNewWhenItHidesInheritedMember ()
		{
			var api = XDocument.Parse (KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture (
				"ChildAsyncName.class", "NestedAsyncTypeBase.class", "NestedAsyncTypeBase$Child.class",
				"NestedAsyncTypeDerived.class"));
			api.Root.AddFirst (XElement.Parse ("<x>" + KotlinStdLib + "</x>").Elements ());
			api.Descendants ("interface").Single (e => ((string) e.Attribute ("name")).EndsWith (".Child", System.StringComparison.Ordinal)).SetAttributeValue ("unnest", "false");

			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (api.ToString ()).Output;

			Assert.Contains ("public new abstract partial class IChildAsync", output);
		}

		[TestMethod]
		public void QualifiesAsyncImplementationCallWhenParameterShadowsName ()
		{
			var api = XDocument.Parse (KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture ("ShadowedAsyncNameSource.class"));
			api.Root.AddFirst (XElement.Parse ("<x>" + KotlinStdLib +
				"<package name='kotlin' jni-name='kotlin'><class abstract='false' deprecated='not deprecated' final='true' name='Unit' static='false' visibility='public' jni-signature='Lkotlin/Unit;' /></package></x>").Elements ());

			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (api.ToString ()).Output;
			var generated = GetGeneratedType (output, "IShadowedAsyncNameSourceAsync");

			Assert.Contains ("await this.LoadAsync (LoadAsync, cancellationToken).ConfigureAwait (false)", generated);
		}

		[TestMethod]
		[DataRow ("IIndependentDefaults")]
		[DataRow ("IRedeclaredDefaults")]
		public void SkipsAsyncBaseWhenDefaultMethodLeavesAnAbstractDeclaration (string name)
		{
			var api = XDocument.Parse (KotlinInlineClassEndToEndTests.BuildApiXmlFromKotlinFixture (
				"Resettable.class", "OtherResettable.class", "RedeclaredResettable.class", "IndependentDefaults.class", "RedeclaredDefaults.class"));
			api.Root.AddFirst (XElement.Parse ("<x>" + KotlinStdLib + "</x>").Elements ());

			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (api.ToString (), defaultInterfaceMethods: true).Output;

			Assert.Contains ($"class {name}Invoker", output);
			Assert.DoesNotContain ($"class {name}Async", output);
		}

		static string GetGeneratedType (string output, string name)
		{
			var start = output.IndexOf ($"public abstract partial class {name}", System.StringComparison.Ordinal);
			Assert.IsTrue (start >= 0, $"Could not find generated type {name}.");
			var openBrace = output.IndexOf ('{', start);
			var depth = 0;
			for (var i = openBrace; i < output.Length; i++) {
				if (output [i] == '{')
					depth++;
				else if (output [i] == '}' && --depth == 0)
					return output.Substring (start, i - start + 1);
			}
			Assert.Fail ($"Could not find the end of generated type {name}.");
			return "";
		}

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
