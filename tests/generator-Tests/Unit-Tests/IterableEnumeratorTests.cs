using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace generatortests
{
	[TestClass]
	public class IterableEnumeratorTests
	{
		// In a real build, `Sequence` comes from the Kotlin standard library binding, and `Iterator` from Mono.Android.
		const string SequenceApi = """
			<api>
				<package name='java.lang' jni-name='java/lang'>
					<class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
				</package>
				<package name='java.util' jni-name='java/util'>
					<interface abstract='true' deprecated='not deprecated' final='false' name='Iterator' static='false' visibility='public' jni-signature='Ljava/util/Iterator;'>
						<typeParameters><typeParameter name='E' /></typeParameters>
					</interface>
				</package>
				<package name='kotlin.sequences' jni-name='kotlin/sequences'>
					<interface abstract='true' deprecated='not deprecated' final='false' name='Sequence' static='false' visibility='public' jni-signature='Lkotlin/sequences/Sequence;'>
						<typeParameters><typeParameter name='T' /></typeParameters>
						<method abstract='true' deprecated='not deprecated' final='false' name='iterator' native='false' return='java.util.Iterator&lt;T&gt;' jni-return='Ljava/util/Iterator;' static='false' synchronized='false' visibility='public' />
					</interface>
				</package>
			</api>
			""";

		// In a real build, these come from Mono.Android.
		const string IterableApi = """
			<api>
				<package name='java.lang' jni-name='java/lang'>
					<class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
					<interface abstract='true' deprecated='not deprecated' final='false' name='Iterable' static='false' visibility='public' jni-signature='Ljava/lang/Iterable;'>
						<typeParameters><typeParameter name='T' /></typeParameters>
						<method abstract='true' deprecated='not deprecated' final='false' name='iterator' native='false' return='java.util.Iterator&lt;T&gt;' jni-return='Ljava/util/Iterator;' static='false' synchronized='false' visibility='public' />
					</interface>
				</package>
				<package name='java.util' jni-name='java/util'>
					<interface abstract='true' deprecated='not deprecated' final='false' name='Iterator' static='false' visibility='public' jni-signature='Ljava/util/Iterator;'>
						<typeParameters><typeParameter name='E' /></typeParameters>
					</interface>
					<interface abstract='true' deprecated='not deprecated' final='false' name='Collection' static='false' visibility='public' jni-signature='Ljava/util/Collection;'>
						<typeParameters><typeParameter name='E' /></typeParameters>
						<implements name='java.lang.Iterable' name-generic-aware='java.lang.Iterable&lt;E&gt;' jni-type='Ljava/lang/Iterable;' />
						<method abstract='true' deprecated='not deprecated' final='false' name='size' native='false' return='int' jni-return='I' static='false' synchronized='false' visibility='public' />
					</interface>
				</package>
			</api>
			""";

		// The test output is written in one namespace, so add the `Java.Util.IIterator` from Mono.Android,
		// and check that the invoker, a C# implementer, `foreach`, and LINQ compile.
		const string Usage = """
			delegate IntPtr _JniMarshal_PP_L (IntPtr jnienv, IntPtr native__this);
			}
			namespace Java.Util {
				public interface IIterator : IJavaObject {
					bool HasNext { get; }
					Java.Lang.Object? Next ();
				}
			}
			namespace Kotlin.Sequences {
				class MySequence : Java.Lang.Object, ISequence {
					public Java.Util.IIterator Iterator () => throw new NotImplementedException ();
				}

				static class Usage {
					static int Count (ISequence sequence)
					{
						int count = 0;
						foreach (Java.Lang.Object? item in sequence)
							count++;
						return count + System.Linq.Enumerable.Count (new MySequence ()) + System.Linq.Enumerable.Count (sequence);
					}
				}
			""";

		[TestMethod]
		public void SequenceImplementsEnumerable ()
		{
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (SequenceApi, defaultInterfaceMethods: true).Output;
			Assert.Contains ("public partial interface ISequence : IJavaObject, IJavaPeerable, global::System.Collections.Generic.IEnumerable<global::Java.Lang.Object>", output);
			Assert.Contains ("global::System.Collections.Generic.IEnumerator<global::Java.Lang.Object> global::System.Collections.Generic.IEnumerable<global::Java.Lang.Object>.GetEnumerator ()", output);
			Assert.Contains ("var iterator = Iterator ();", output);
			Assert.DoesNotContain ("iterator.Dispose ();", output);
			KotlinInlineClassEndToEndTests.AssertCompiles (output + Usage, "Kotlin.Sequences");

			output = KotlinInlineClassEndToEndTests.GenerateCSharp (SequenceApi, nullableReferenceTypes: true, defaultInterfaceMethods: true).Output;
			Assert.Contains ("global::System.Collections.Generic.IEnumerable<global::Java.Lang.Object?>", output);
			KotlinInlineClassEndToEndTests.AssertCompiles (output + Usage, "Kotlin.Sequences");
		}

		[TestMethod]
		public void IterableImplementsEnumerable ()
		{
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (IterableApi, defaultInterfaceMethods: true).Output;
			Assert.Contains ("public partial interface IIterable : IJavaObject, IJavaPeerable, global::System.Collections.Generic.IEnumerable<global::Java.Lang.Object>", output);
			// `ICollection` gets the default members from `IIterable`.
			Assert.Contains ("public partial interface ICollection : Java.Lang.IIterable {", output);
			Assert.AreEqual (1, output.Split ("IEnumerable<global::Java.Lang.Object>.GetEnumerator ()").Length - 1);
		}

		[TestMethod]
		public void NoEnumerableWithoutDefaultInterfaceMethods ()
		{
			Assert.DoesNotContain ("IEnumerable", KotlinInlineClassEndToEndTests.GenerateCSharp (SequenceApi).Output);
			Assert.DoesNotContain ("IEnumerable", KotlinInlineClassEndToEndTests.GenerateCSharp (IterableApi).Output);
		}
	}
}
