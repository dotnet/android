using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Java.Interop {

	[EditorBrowsable (EditorBrowsableState.Never)]
	public static class EventHelper {

		// Keeps each listener implementor alive for as long as the object that holds its WeakReference is
		// reachable, through a dependent handle keyed by that WeakReference. The generated bindings keep the
		// WeakReference in a field of the owner, so while the owner is reachable the GC marks its implementors,
		// and they are not GC bridge candidates on every collection; once the owner dies they are handled
		// exactly as before. A dependent handle is not an object graph edge, so an owner and its implementor
		// never end up in one strongly connected component, which the bridge would have to link with
		// monodroidAddReference and which framework types such as android.view.View do not implement.
		// The key is the WeakReference and not the owner: an owner can subscribe to several events and
		// ConditionalWeakTable holds one value per key, and RemoveEventHandler receives the field, not the owner.
		static readonly ConditionalWeakTable<WeakReference, object> implementors = new ();

		public static void AddEventHandler<TInterface, TImplementor> (
				ref WeakReference? implementor,
				Func<TImplementor> creator,
				Action<TInterface> setListener,
				Action<TImplementor> add)
			where TImplementor : Java.Lang.Object, TInterface
		{
			TImplementor? impl = null;
			if (implementor == null || (impl = (TImplementor?) implementor.Target) == null) {
				impl = creator ();
				var reference = new WeakReference (impl, true);
				var previous = implementor;
				implementors.Add (reference, impl);
				implementor = reference;
				try {
					setListener (impl);
				} catch {
					if (ReferenceEquals (implementor, reference)) {
						implementor = previous;
						implementors.Remove (reference);
					}
					throw;
				}
			}
			add (impl);
		}

		public static void RemoveEventHandler<TInterface, TImplementor> (
				ref WeakReference? implementor,
				Func<TImplementor, bool> empty,
				Action<TInterface> unsetListener,
				Action<TImplementor> remove)
			where TImplementor : Java.Lang.Object, TInterface
		{
			TImplementor? impl = null;
			if (implementor == null || (impl = (TImplementor?) implementor.Target) == null)
				return;
			remove (impl);
			if (empty (impl)) {
				unsetListener (impl);
				implementors.Remove (implementor);
				impl = null;
				implementor.Target = null;
				implementor = null;
			}
		}
	}
}

