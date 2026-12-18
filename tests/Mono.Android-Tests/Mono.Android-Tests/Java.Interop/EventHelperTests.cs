#nullable enable

using System;
using System.Runtime.CompilerServices;

using Java.Interop;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Java.InteropTests {

	[TestClass]
	public class EventHelperTests {

		sealed class EventOwner {
			public WeakReference? Implementor;
		}

		static void ForceGC ()
		{
			GC.Collect (GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
			GC.WaitForPendingFinalizers ();
			GC.Collect (GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
		}

		[MethodImpl (MethodImplOptions.NoInlining)]
		static WeakReference AddImplementor (EventOwner owner)
		{
			EventHelper.AddEventHandler<Java.Lang.ICharSequence, Java.Lang.String> (
				ref owner.Implementor,
				() => new Java.Lang.String ("event"),
				_ => { },
				_ => { });
			return new WeakReference (owner.Implementor!.Target);
		}

		[TestMethod]
		public void ImplementorStaysAliveWhileOwnerIsReachable ()
		{
			var owner = new EventOwner ();
			var weak = AddImplementor (owner);
			ForceGC ();
			Assert.IsTrue (weak.IsAlive, "The implementor must not be collected while the owner is reachable.");
			GC.KeepAlive (owner);

			owner = null!;
			ForceGC ();
			Assert.IsFalse (weak.IsAlive, "The implementor must be collectible after the owner is gone.");
		}

		[TestMethod]
		public void AddEventHandlerSetterFailureLeavesImplementorUnregistered ()
		{
			var owner = new EventOwner ();
			int attempts = 0;
			Action<Java.Lang.ICharSequence> setListener = _ => {
				if (++attempts == 1)
					throw new InvalidOperationException ("setListener failed");
			};

			Assert.ThrowsExactly<InvalidOperationException> (() =>
				EventHelper.AddEventHandler<Java.Lang.ICharSequence, Java.Lang.String> (
					ref owner.Implementor,
					() => new Java.Lang.String ("event"),
					setListener,
					_ => { }));
			Assert.IsNull (owner.Implementor);

			EventHelper.AddEventHandler<Java.Lang.ICharSequence, Java.Lang.String> (
				ref owner.Implementor,
				() => new Java.Lang.String ("event"),
				setListener,
				_ => { });
			Assert.IsNotNull (owner.Implementor);
			var weak = new WeakReference (owner.Implementor.Target);
			ForceGC ();
			Assert.IsTrue (weak.IsAlive, "The implementor must stay alive after a successful retry.");
			GC.KeepAlive (owner);
		}
	}
}
