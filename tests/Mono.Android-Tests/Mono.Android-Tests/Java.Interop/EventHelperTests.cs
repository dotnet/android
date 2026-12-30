#nullable enable

using System;
using System.Runtime.CompilerServices;

using Java.Interop;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Java.InteropTests {

	[TestClass]
	public class EventHelperTests {

		interface ITestEvent {
		}

		sealed class EventOwner {
			public WeakReference? Implementor;
		}

		sealed class CapturingImplementor : Java.Lang.Object, ITestEvent {
			public Action? Handler;

			public bool IsEmpty => Handler == null;

			public CapturingImplementor ()
			{
			}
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

		[MethodImpl (MethodImplOptions.NoInlining)]
		static WeakReference AddImplementorAndDropOwner ()
		{
			var owner = new EventOwner ();
			return AddImplementor (owner);
		}

		[MethodImpl (MethodImplOptions.NoInlining)]
		static WeakReference AddImplementorWithCapturingHandler (EventOwner owner)
		{
			EventHelper.AddEventHandler<ITestEvent, CapturingImplementor> (
				ref owner.Implementor,
				() => new CapturingImplementor (),
				_ => { },
				impl => impl.Handler += () => GC.KeepAlive (owner));
			return new WeakReference (owner.Implementor!.Target);
		}

		[MethodImpl (MethodImplOptions.NoInlining)]
		static WeakReference AddImplementorWithCapturingHandlerAndDropOwner ()
		{
			var owner = new EventOwner ();
			return AddImplementorWithCapturingHandler (owner);
		}

		[MethodImpl (MethodImplOptions.NoInlining)]
		static (WeakReference Weak, EventOwner Owner) AddAndRemoveAllHandlers ()
		{
			var owner = new EventOwner ();
			var first = new Action (() => GC.KeepAlive (owner));
			var second = new Action (() => GC.KeepAlive (owner));
			EventHelper.AddEventHandler<ITestEvent, CapturingImplementor> (
				ref owner.Implementor,
				() => new CapturingImplementor (),
				_ => { },
				impl => impl.Handler += first);
			EventHelper.AddEventHandler<ITestEvent, CapturingImplementor> (
				ref owner.Implementor,
				() => new CapturingImplementor (),
				_ => { },
				impl => impl.Handler += second);
			var weak = new WeakReference (owner.Implementor!.Target);

			int unsetCalls = 0;
			EventHelper.RemoveEventHandler<ITestEvent, CapturingImplementor> (
				ref owner.Implementor,
				impl => impl.IsEmpty,
				_ => unsetCalls++,
				impl => impl.Handler -= first);
			Assert.AreEqual (0, unsetCalls);
			Assert.IsNotNull (owner.Implementor);
			ForceGC ();
			Assert.IsTrue (weak.IsAlive, "The implementor must stay alive until the last handler is removed.");
			GC.KeepAlive (owner);

			EventHelper.RemoveEventHandler<ITestEvent, CapturingImplementor> (
				ref owner.Implementor,
				impl => impl.IsEmpty,
				_ => unsetCalls++,
				impl => impl.Handler -= second);
			Assert.AreEqual (1, unsetCalls);
			Assert.IsNull (owner.Implementor);
			return (weak, owner);
		}

		[MethodImpl (MethodImplOptions.NoInlining)]
		static void ForceGCAndAssertCollected (WeakReference weak, EventOwner owner)
		{
			ForceGC ();
			Assert.IsFalse (weak.IsAlive, "The implementor must be collectible after the last handler is removed while the owner is still alive.");
			GC.KeepAlive (owner);
		}

		[TestMethod]
		public void ImplementorStaysAliveWhileOwnerIsReachable ()
		{
			var owner = new EventOwner ();
			var weak = AddImplementor (owner);
			ForceGC ();
			Assert.IsTrue (weak.IsAlive, "The implementor must not be collected while the owner is reachable.");
			GC.KeepAlive (owner);

			weak = AddImplementorAndDropOwner ();
			ForceGC ();
			Assert.IsFalse (weak.IsAlive, "The implementor must be collectible after the owner is gone.");
		}

		[TestMethod]
		public void ImplementorWithOwnerCapturingHandlerStaysAliveWhileOwnerIsReachable ()
		{
			var owner = new EventOwner ();
			var weak = AddImplementorWithCapturingHandler (owner);
			ForceGC ();
			Assert.IsTrue (weak.IsAlive, "The implementor must not be collected while the owner is reachable, even when the handler captures the owner.");
			GC.KeepAlive (owner);

			var dropped = AddImplementorWithCapturingHandlerAndDropOwner ();
			ForceGC ();
			Assert.IsFalse (dropped.IsAlive, "The implementor must be collectible after the owner is gone, even when the handler captures the owner.");
		}

		[TestMethod]
		public void RemoveLastEventHandlerReleasesImplementorWhileOwnerIsAlive ()
		{
			var (weak, owner) = AddAndRemoveAllHandlers ();
			ForceGCAndAssertCollected (weak, owner);
		}

		[TestMethod]
		public void ReentrantSubscriptionUsesTheInstalledImplementor ()
		{
			var owner = new EventOwner ();
			CapturingImplementor? installed = null;
			int installs = 0;
			int outer = 0;
			int inner = 0;

			void SetListener (ITestEvent value)
			{
				installed = (CapturingImplementor) value;
				if (++installs == 1)
					Subscribe (() => inner++);
			}

			void Subscribe (Action handler)
			{
				EventHelper.AddEventHandler<ITestEvent, CapturingImplementor> (
					ref owner.Implementor,
					() => new CapturingImplementor (),
					SetListener,
					impl => impl.Handler += handler);
			}

			Subscribe (() => outer++);
			installed!.Handler!.Invoke ();
			Assert.AreEqual (1, outer);
			Assert.AreEqual (1, inner);
			Assert.AreEqual (1, installs);
			Assert.AreSame (installed, owner.Implementor!.Target);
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
