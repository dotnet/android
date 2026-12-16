#nullable enable

using System;
using System.Globalization;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;

namespace Java.Interop
{
	[ExtendedLayout (ExtendedLayoutKind.CStruct)]
	[SuppressMessage ("Performance", "CA1823:Avoid unused private fields", Justification = "Fields preserve the unmanaged JavaVM vtable layout.")]
	// These fields are populated from native memory and some are only present to preserve the JavaVM vtable layout.
#pragma warning disable CS0169, CS0649
	struct JavaVMInterface {
		// SAFETY: Field access only copies addresses; vtable invocation is confined to the unsafe blocks below.
		safe IntPtr reserved0;
		safe IntPtr reserved1;
		safe IntPtr reserved2;

		safe delegate* unmanaged<IntPtr, int> destroyJavaVM;
		safe delegate* unmanaged<IntPtr, IntPtr*, JavaVMThreadAttachArgs*, int> attachCurrentThread;
		safe delegate* unmanaged<IntPtr, int> detachCurrentThread;
		safe delegate* unmanaged<IntPtr, IntPtr*, int, int> getEnv;
		safe delegate* unmanaged<IntPtr, IntPtr*, IntPtr, int> attachCurrentThreadAsDaemon;

		public int DestroyJavaVM (IntPtr javavm)
		{
			// SAFETY: Runtime initialization binds this vtable to javavm; disposal controls when that VM is destroyed.
			return unsafe (destroyJavaVM (javavm));
		}

		/// <safety>
		/// A nonzero args.name must address readable NUL-terminated storage in the VM's expected encoding
		/// until attachment returns, including failure. Keep args.group's global reference live.
		/// The arguments and writable output must not be concurrently mutated or released through aliases.
		/// This vtable and javavm must refer to the same live VM.
		/// </safety>
		public unsafe int AttachCurrentThread (IntPtr javavm, out IntPtr env, ref JavaVMThreadAttachArgs args)
		{
			unsafe {
				// SAFETY: Pin both writable ref slots; caller supplies the VM and live name/group storage.
				fixed (IntPtr* envp = &env)
				fixed (JavaVMThreadAttachArgs* argsp = &args)
					return attachCurrentThread (javavm, envp, argsp);
			}
		}

		public int GetEnv (IntPtr javavm, out IntPtr envptr, int version)
		{
			unsafe {
				// SAFETY: Pin one address-sized output slot for the vtable bound to this live VM.
				fixed (IntPtr* envp = &envptr)
					return getEnv (javavm, envp, version);
			}
		}
	}
#pragma warning restore CS0169, CS0649

	public enum JniVersion {
		// v1_1    = 0x00010001,
		v1_2    = 0x00010002,
		v1_4    = 0x00010004,
		v1_6	= 0x00010006,
	}

	[ExtendedLayout (ExtendedLayoutKind.CStruct)]
	struct JavaVMThreadAttachArgs {
		// SAFETY: Non-overlapping scalar storage; attachment retains its separate caller contract for referenced memory.
		public  safe JniVersion     version;    /*		 must be >= JNI_VERSION_1_2 */
		public  safe IntPtr         name;       /*		 NULL or name of thread as modified UTF-8 str */
		public  safe IntPtr         group;      /*		 global ref of a ThreadGroup object, or NULL */
	}


	partial class JniRuntime {
		public partial class CreationOptions {

			public  bool                        TrackIDs                    {get; set;}
			public  bool                        DestroyRuntimeOnDispose     {get; set;}

			// Prefer JNIEnv::NewObject() over JNIEnv::AllocObject() + JNIEnv::CallNonvirtualVoidMethod()
			[Obsolete ("No longer supported")]
			public  bool                        NewObjectRequired           {get; set;}

			public  JniVersion                  JniVersion                  {get; set;}

			public  IntPtr                      InvocationPointer           {get; set;}
			public  IntPtr                      EnvironmentPointer          {get; set;}
			/// <summary>Optional callback for registering native cleanup for threads attached by this runtime.</summary>
			/// <remarks>When not set, threads that this runtime attaches stay attached to the VM when they exit.</remarks>
			/// <safety>
			/// When set, must be a process-lifetime function with the declared unmanaged ABI. It receives a JNI environment
			/// belonging to the current thread, supports concurrent calls, and must not detach the thread before returning.
			/// </safety>
			public safe delegate* unmanaged<IntPtr, void> ThreadDetachCallback {get; init;}

			public  JniObjectReference          ClassLoader                 {get; set;}
			[Obsolete ("No longer supported; Class.forName() is now used instead")]
			public  IntPtr                      ClassLoader_LoadClass_id    {get; set;}

			public  JniObjectReferenceManager?  ObjectReferenceManager      {get; set;}
			public  JniTypeManager?             TypeManager                 {get; set;}
			public  string?                     JvmLibraryPath              {get; set;}

			public CreationOptions ()
			{
				JniVersion                  = JniVersion.v1_2;
			}
		}
	}

	partial class JniRuntime {

		interface ISetRuntime {
			void OnSetRuntime (JniRuntime runtime);
		}
	}

	public partial class JniRuntime : IDisposable
	{
		const   int     JNI_OK          = 0;
		const   int     JNI_EDETACHED   = -2;

		static Dictionary<IntPtr, JniRuntime>   Runtimes = new Dictionary<IntPtr, JniRuntime> ();

		public static IEnumerable<JniRuntime> GetRegisteredRuntimes ()
		{
			return Runtimes.Values;
		}

		public static JniRuntime? GetRegisteredRuntime (IntPtr invocationPointer)
		{
			lock (Runtimes) {
				return Runtimes.TryGetValue (invocationPointer, out var vm)
					? vm
					: null;
			}
		}

		[Obsolete ("Not sensible/usable at this level, and cannot work on e.g. Android.  " +
				"Please rethink your structure instead of relying on desktop/JRE-specific runtime helpers.", error: true)]
		[SuppressMessage ("Design", "CA1024:Use properties where appropriate",
				Justification = "ABI compatibility")]
		public static IEnumerable<IntPtr> GetAvailableInvocationPointers ()
		{
			throw new NotSupportedException ();
		}

		static JniRuntime? current;
		public static JniRuntime CurrentRuntime {
			get {
				var c   = current;
				if (c != null)
					return c;
				int     count   = 0;
				lock (Runtimes) {
					foreach (var vm in Runtimes.Values) {
						if (count++ == 0)
							c = vm;
					}
				}
				if (count == 1) {
					Interlocked.CompareExchange (ref current, c, null);
					return c!;
				}
				if (count > 1)
					throw new NotSupportedException (string.Format (CultureInfo.InvariantCulture, "Found {0} known Java Runtime instances. Don't know which to use. Use JniRuntime.SetCurrent().", count));
				Debug.Assert (count == 0);
				throw new NotSupportedException ("No available Java runtime to attach to. Please create one.");
			}
		}

		public static void SetCurrent (JniRuntime newCurrent)
		{
			ArgumentNullException.ThrowIfNull (newCurrent);
			lock (Runtimes) {
				Runtimes [newCurrent.InvocationPointer] = newCurrent;
			}
			current = newCurrent;
		}

		readonly Lock                                   TrackedInstancesLock = new ();
		readonly Dictionary<IntPtr, IDisposable>        TrackedInstances     = new Dictionary<IntPtr, IDisposable> ();

		JavaVMInterface                                 Invoker;
		bool                                            DestroyRuntimeOnDispose;

		internal    JniObjectReference                  ClassLoader;

		public  IntPtr                                  InvocationPointer   {get; private set;}

		public      JniVersion                          JniVersion          {get; private set;}

		internal    bool                                TrackIDs            {get; private set;}
		readonly safe delegate* unmanaged<IntPtr, void> registerThreadDetach;

		/// <safety>
		/// The VM in <paramref name="options"/> must have the JNI invocation-table ABI and remain live
		/// for the runtime lifetime. A supplied environment must belong to that VM and the current thread,
		/// with readable JNI table storage. When only the VM is supplied, initialization obtains an environment
		/// through GetEnv or attaches the current thread. Any supplied class-loader reference must remain live
		/// until initialization duplicates it; local references must belong to the current thread.
		/// A thread-detachment callback in <paramref name="options"/>, if any, must have a process lifetime.
		/// Do not concurrently destroy the VM, release the loader, or mutate the supplied options while construction
		/// reads them. Construction can publish runtime state before it throws; failure alone does not release native
		/// resources or authorize invalidating outstanding JNI references. If DestroyRuntimeOnDispose is set,
		/// disposal must be the sole owner of VM destruction after all other VM users have stopped.
		/// </safety>
		protected unsafe JniRuntime (CreationOptions options)
		{
			ArgumentNullException.ThrowIfNull (options);
			if (options.InvocationPointer == IntPtr.Zero && options.EnvironmentPointer == IntPtr.Zero)
				throw new ArgumentException ("Need either options.InvocationPointer or options.EnvironmentPointer!", nameof (options));

			TrackIDs     = options.TrackIDs;
			DestroyRuntimeOnDispose     = options.DestroyRuntimeOnDispose;
			registerThreadDetach = options.ThreadDetachCallback;

			JniVersion          = options.JniVersion;

			if (options.InvocationPointer == IntPtr.Zero && options.EnvironmentPointer != IntPtr.Zero) {
				// SAFETY: The supplying runtime keeps options.EnvironmentPointer live on this JNI thread through lookup.
				InvocationPointer   = unsafe (GetInvocationPointerFromEnvironmentPointer (options.EnvironmentPointer));
			} else {
				InvocationPointer   = options.InvocationPointer;
			}
			// SAFETY: CreationOptions must identify a live JavaVM with a readable invocation table; nonzero checks alone
			// do not validate that external storage. Copy the table while that runtime remains alive.
			Invoker = unsafe (*(JavaVMInterface*) Marshal.ReadIntPtr (InvocationPointer));

			SetValueManager (options);

			ObjectReferenceManager      = SetRuntime (options.ObjectReferenceManager ?? throw new NotSupportedException ($"Please set {nameof (CreationOptions)}.{nameof (options.ObjectReferenceManager)}!"));
			TypeManager                 = SetRuntime (options.TypeManager ?? throw new NotSupportedException ($"Please set {nameof (CreationOptions)}.{nameof (options.TypeManager)}!"));

			if (Interlocked.CompareExchange (ref current, this, null) != null) {
				Debug.WriteLine ("WARNING: More than one JniRuntime instance created. This is DOOMED TO FAIL.");
			}

			lock (Runtimes) {
				Runtimes [InvocationPointer] = this;
			}

			var envp    = options.EnvironmentPointer;
			if (envp == IntPtr.Zero) {
				envp = _AttachCurrentThread ();
			}
			var env     = new JniEnvironmentInfo (envp, this);
			JniEnvironment.SetEnvironmentInfo (env);

			ClassLoader = options.ClassLoader;
			if (ClassLoader.IsValid) {
				ClassLoader = ClassLoader.NewGlobalRef ();
			} else {
				using (var t = new JniType ("java/lang/ClassLoader")) {
					var m       = t.GetStaticMethod ("getSystemClassLoader", "()Ljava/lang/ClassLoader;");
					// SAFETY: m resolves ClassLoader.getSystemClassLoader()ClassLoader with no arguments.
					var loader = unsafe (JniEnvironment.StaticMethods.CallStaticObjectMethod (t.PeerReference, m));
					ClassLoader = loader.NewGlobalRef ();
					JniObjectReference.Dispose (ref loader);
				}
			}
		}

		/// <safety>
		/// <paramref name="envp"/> must be a live JNI environment for the calling thread,
		/// with a valid GetJavaVM function-table entry, throughout the call.
		/// A nonzero address is not validated here. The returned JavaVM pointer is borrowed;
		/// the VM must remain alive for its subsequent use. A failing JNI status throws.
		/// </safety>
		static unsafe IntPtr GetInvocationPointerFromEnvironmentPointer (IntPtr envp)
		{
			if (envp == IntPtr.Zero)
				throw new ArgumentNullException (nameof (envp));

			IntPtr vm   = IntPtr.Zero;
			// SAFETY: The caller owns the current-thread JNI environment's validity.
			// JNI writes only the synchronous pointer-sized output slot; &vm does not escape.
			int r = unsafe (JniNativeMethods.GetJavaVM (envp, &vm));
			if (r != JNI_OK) {
				throw new InvalidOperationException ($"Could not obtain JavaVM* from JNIEnv*; JNIEnv::GetJavaVM() returned {r}!");
			}
			return vm;
		}

		T SetRuntime<T> (T value)
			where T : class, ISetRuntime
		{
			if (value == null)
				throw new NotSupportedException ();

			value.OnSetRuntime (this);
			return value;
		}

		partial void SetValueManager (CreationOptions options);

		~JniRuntime ()
		{
			Dispose (false);
		}

		public virtual string? GetCurrentManagedThreadName ()
		{
			return null;
		}

		public virtual string? GetCurrentManagedThreadStackTrace (int skipFrames = 0, bool fNeedFileInfo = false)
		{
			return null;
		}

		public virtual void FailFast (string? message)
		{
			var m = typeof (Environment).GetMethod ("FailFast");

			if (m is null)
				Environment.Exit (1);

			m!.Invoke (null, new object?[]{ message });
		}

		public override string ToString ()
		{
			return string.Format (CultureInfo.InvariantCulture, "{0}(0x{1})", GetType ().FullName, InvocationPointer.ToString ("x", CultureInfo.InvariantCulture));
		}

		public void Dispose ()
		{
			Dispose (true);
			GC.SuppressFinalize (this);
		}

		protected virtual void Dispose (bool disposing)
		{
			if (InvocationPointer == IntPtr.Zero)
				return;

			Interlocked.CompareExchange (ref current, null, this);

			lock (Runtimes) {
				if (Runtimes.TryGetValue (InvocationPointer, out var vm) && vm == this) {
					Runtimes.Remove (InvocationPointer);
				}
			}

			if (disposing) {
				JniObjectReference.Dispose (ref ClassLoader);

				ClearTrackedReferences ();
				valueManager?.Dispose ();
				TypeManager.Dispose ();
				ObjectReferenceManager.Dispose ();

				var environments = JniEnvironment.Info.Values;
				for (int i = 0; i < environments.Count; ++i) {
					var e = environments [i];
					if (e.Runtime != this)
						continue;
					environments [i].Dispose ();
				}
			}

			if (DestroyRuntimeOnDispose) {
				DestroyRuntime ();
			}
			InvocationPointer   = IntPtr.Zero;
			Invoker             = default (JavaVMInterface);
		}

		public void AttachCurrentThread (string? name = null, JniObjectReference group = default (JniObjectReference))
		{
			var jnienv  = _AttachCurrentThread (name, group);
			JniEnvironment.SetEnvironmentPointer (jnienv, this);
		}

		internal    IntPtr  _AttachCurrentThread (string? name = null, JniObjectReference group = default (JniObjectReference))
		{
			AssertValid ();
			int status = Invoker.GetEnv (InvocationPointer, out IntPtr jnienv, (int) JniVersion);
			if (status == JNI_OK) {
				if (jnienv == IntPtr.Zero)
					throw new InvalidOperationException ("GetEnv returned a null JNIEnv.");
				return jnienv;
			}
			if (status != JNI_EDETACHED)
				throw new NotSupportedException ("GetEnv returned " + status.ToString (CultureInfo.InvariantCulture));

			var threadArgs = new JavaVMThreadAttachArgs () {
				version = JniVersion,
			};
			try {
				if (name != null)
					threadArgs.name = Marshal.StringToHGlobalAnsi (name);
				if (group.IsValid)
					threadArgs.group = group.Handle;
				// SAFETY: threadArgs is local; its optional name allocation and supplied group stay live through attachment.
				int r = unsafe (Invoker.AttachCurrentThread (InvocationPointer, out jnienv, ref threadArgs));
				if (r != JNI_OK)
					throw new NotSupportedException ("AttachCurrentThread returned " + r.ToString (CultureInfo.InvariantCulture));
				if (jnienv == IntPtr.Zero)
					throw new InvalidOperationException ("AttachCurrentThread returned a null JNIEnv.");
				if (registerThreadDetach != null) {
					unsafe {
						// SAFETY: The host supplies a process-lifetime native callback, and jnienv belongs to this thread.
						registerThreadDetach (jnienv);
					}
				}
				return jnienv;
			} finally {
				unsafe {
					// SAFETY: Free only the HGlobal allocated above, after attachment returns or throws; zero is permitted.
					Marshal.FreeHGlobal (threadArgs.name);
				}
			}
		}

		void AssertValid ()
		{
			if (InvocationPointer == IntPtr.Zero)
				throw new ObjectDisposedException (nameof (JniRuntime));
		}

		public void DestroyRuntime ()
		{
			AssertValid ();
			Invoker.DestroyJavaVM (InvocationPointer);
		}

		public virtual Exception? GetExceptionForThrowable (ref JniObjectReference reference, JniObjectReferenceOptions options)
		{
			return ValueManager.GetValue<Exception> (ref reference, options);
		}

		public int GlobalReferenceCount {
			get {return ObjectReferenceManager.GlobalReferenceCount;}
		}

		public int WeakGlobalReferenceCount {
			get {return ObjectReferenceManager.WeakGlobalReferenceCount;}
		}

		public JniObjectReferenceManager    ObjectReferenceManager      {get; private set;}
		public JniTypeManager               TypeManager                 {get; private set;}

		internal void Track (JniType value)
		{
			lock (TrackedInstancesLock) {
				if (!TrackedInstances.ContainsKey (value.PeerReference.Handle))
					TrackedInstances [value.PeerReference.Handle] = value;
			}
		}

		internal void UnTrack (IntPtr key)
		{
			lock (TrackedInstancesLock) {
				if (TrackedInstances.ContainsKey (key))
					TrackedInstances.Remove (key);
			}
		}

		void ClearTrackedReferences ()
		{
			List<IDisposable> values;
			lock (TrackedInstancesLock) {
				// Dispose untracks each owner only after successful unregistration.
				// Pre-clearing would drop callback roots if unregistration fails.
				values = new List<IDisposable> (TrackedInstances.Values);
			}

			foreach (var d in values)
				d.Dispose ();
		}

		public virtual bool ExceptionShouldTransitionToJni (Exception e)
		{
			return !Debugger.IsAttached;
		}
	}

	partial class JniRuntime {

		public virtual void OnEnterMarshalMethod ()
		{
			ValueManager.WaitForGCBridgeProcessing ();
		}

		public virtual void OnUserUnhandledException (ref JniTransition transition, Exception e)
		{
			transition.SetPendingException (e);
			Debugger.BreakForUserUnhandledException (e);
		}

		public virtual void RaisePendingException (Exception pendingException)
		{
			ArgumentNullException.ThrowIfNull (pendingException);
			if (pendingException is not JavaException throwable)
				throw new NotSupportedException ($"Runtime '{GetType ().FullName}' must override {nameof (RaisePendingException)} to marshal managed exceptions to Java.");

			JniEnvironment.Exceptions.Throw (throwable.PeerReference);
			GC.KeepAlive (throwable);
		}
	}
}
