using System;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Java;
using System.Threading;

using Java.Interop;
using Java.Interop.Tools.TypeNameMappings;

using Microsoft.Android.Runtime;
using RuntimeFeature = Microsoft.Android.Runtime.RuntimeFeature;

namespace Android.Runtime
{
	static internal partial class JNIEnvInit
	{
#pragma warning disable 0649
		// NOTE: Keep this in sync with the native side in src/native/common/include/managed-interface.hh
		[ExtendedLayout (ExtendedLayoutKind.CStruct)]
		internal struct JnienvInitializeArgs {
			// SAFETY: Fields copy non-overlapping scalar values and addresses; native use keeps its existing unsafe contracts.
			public safe IntPtr          javaVm;
			public safe IntPtr          env;
			public safe IntPtr          grefLoader;
			public safe uint            logCategories;
			public safe int             grefGcThreshold;
			public safe IntPtr          grefIGCUserPeer;
			public safe byte            brokenExceptionTransitions;
			public safe int             packageNamingPolicy;
			public safe byte            ioExceptionType;
			public safe IntPtr          jniRemappingData;
			public safe IntPtr          propagateUncaughtExceptionFn;
			public safe int             maxGrefCount;
			public safe delegate* unmanaged<delegate* unmanaged<MarkCrossReferencesArgs*, void>, delegate* unmanaged<MarkCrossReferencesArgs*, void>> initializeGCBridge;
			public safe delegate* unmanaged<IntPtr, void> registerThreadDetach;
			public safe IntPtr          gcBridgeProcessingActive;
		}
#pragma warning restore 0649

		internal static bool PropagateExceptions;
		internal static BoundExceptionType BoundExceptionType;
		internal static int gref_gc_threshold;
		internal static int max_gref_count;
		internal static IntPtr grefIGCUserPeer_class;

		internal static JniRuntime? androidRuntime;

		[UnmanagedCallersOnly]
		static void PropagateUncaughtException (IntPtr env, IntPtr javaThread, IntPtr javaException)
		{
			unsafe {
				// SAFETY: the registered native callback supplies this thread's live environment and
				// borrowed Throwable; reporting completes within the callback without transferring its input reference.
				JNIEnv.PropagateUncaughtException (env, javaThread, javaException);
			}
		}

		/// <safety>
		/// <paramref name="args"/> must come from the native host with the matching descriptor layout,
		/// process-lifetime remapping data and thread-detachment callback, and a runtime-lifetime grefIGCUserPeer reference.
		/// </safety>
		internal static unsafe void InitializeBeforeRuntimeCreation (JnienvInitializeArgs args)
		{
			unsafe {
				// SAFETY: the native host retains the remapping body and GC user-peer global beyond initialization.
				InitializeCommonState (args);
			}
			TypeMapLoader.Initialize ();
		}

		internal static void InitializeMaxGrefCounts (JnienvInitializeArgs args)
		{
			gref_gc_threshold = args.grefGcThreshold;
			max_gref_count = args.maxGrefCount;
		}

		// NOTE: should have different name than `Initialize` to avoid:
		// * Assertion at /__w/1/s/src/mono/mono/metadata/icall.c:6258, condition `!only_unmanaged_callers_only' not met
		// Only used for NativeAOT after the runtime has been created. CoreCLR uses Initialize().
		/// <safety>
		/// <paramref name="args"/> must retain the native host's matching descriptor and process-lifetime
		/// GC-bridge initializer. Its VM and global references must remain live for the runtime lifetime.
		/// </safety>
		internal static unsafe void InitializeNativeAotRuntime (JniRuntime runtime, JnienvInitializeArgs args)
		{
			if (!RuntimeFeature.IsNativeAotRuntime) {
				throw new NotSupportedException ("JNIEnvInit.InitializeNativeAotRuntime can only be used to initialize NativeAOT.");
			}
			if (RuntimeFeature.IsCoreClrRuntime) {
				throw new NotSupportedException ("Internal error: NativeAOT cannot be enabled with CoreCLR.");
			}

			if (RuntimeFeature.StartupNoGCRegion) {
				StartupNoGCRegion.Start ();
			}
			androidRuntime = runtime;
			JniRuntime.SetCurrent (runtime);
			unsafe {
				// SAFETY: the caller retains the native host's process-lifetime initializer and matching runtime descriptor.
				JavaMarshalGCBridge.Initialize (args);
			}
			TrimmableTypeMap.RegisterNativeMethods ();
			SetSynchronizationContext ();
		}

		// Only used for CoreCLR. NativeAOT uses InitializeNativeAotRuntime().
		/// <safety>
		/// <paramref name="args"/> must address the native host's readable and writable initialization descriptor
		/// for the call. Its VM and grefIGCUserPeer must outlive the runtime, the environment must belong to
		/// the current thread, and remapping data must remain valid for the process lifetime. The grefLoader reference must
		/// remain live for this call; the runtime creates its own global reference.
		/// </safety>
		[UnmanagedCallersOnly]
		internal static unsafe void Initialize (JnienvInitializeArgs* args)
		{
			unsafe {
				// SAFETY: the native host retains the descriptor and loader for this call, and the VM and GC user-peer global for the runtime lifetime.
				ArgumentNullException.ThrowIfNull (args);
				if (RuntimeFeature.IsNativeAotRuntime) {
					throw new NotSupportedException ("JNIEnvInit.Initialize cannot be used to initialize NativeAOT.");
				}
				if (!RuntimeFeature.IsCoreClrRuntime) {
					throw new NotSupportedException ("Internal error: CoreCLR must be enabled.");
				}

				if (RuntimeFeature.StartupNoGCRegion) {
					StartupNoGCRegion.Start ();
				}

				InitializeBeforeRuntimeCreation (*args);

				androidRuntime = new AndroidRuntime (
						args->env,
						args->javaVm,
						args->grefLoader,
						args->registerThreadDetach,
						new TrimmableTypeMapTypeManager (),
						new TrimmableTypeMapValueManager ()
				);
				JniRuntime.SetCurrent (androidRuntime);
				JavaMarshalGCBridge.Initialize (*args);
				TrimmableTypeMap.RegisterNativeMethods ();

				args->propagateUncaughtExceptionFn = (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, IntPtr, void>)&PropagateUncaughtException;

				RunStartupHooksIfNeeded ();
				SetSynchronizationContext ();
			}
		}

		/// <safety>
		/// <paramref name="args"/> must retain its native remapping body and thread-detachment callback
		/// for the process lifetime and its grefIGCUserPeer reference for the runtime lifetime.
		/// </safety>
		static unsafe void InitializeCommonState (JnienvInitializeArgs args)
		{
			Logger.SetLogCategories ((LogCategories)args.logCategories);

			InitializeMaxGrefCounts (args);
			if (RuntimeFeature.JniRemapping) {
				unsafe {
					// SAFETY: the host supplies the process-lifetime descriptor and remapping body.
					JniRemappingLookup.Initialize (args.jniRemappingData);
				}
			}
			BoundExceptionType = (BoundExceptionType)args.ioExceptionType;
			grefIGCUserPeer_class = args.grefIGCUserPeer;
			PropagateExceptions = args.brokenExceptionTransitions == 0;
			JavaNativeTypeManager.PackageNamingPolicy = (PackageNamingPolicy)args.packageNamingPolicy;
		}

		// Startup hooks are intentionally trim-unsafe and covered by the CoreCLR-only runtime test.
		[UnconditionalSuppressMessage ("Trimming", "IL2026", Justification = "Startup hook support is tested as an intentionally trim-unsafe feature.")]
		static void RunStartupHooksIfNeeded ()
		{
			// Return if startup hooks are disabled or not CoreCLR
			if (!RuntimeFeature.IsCoreClrRuntime)
				return;
			if (!RuntimeFeature.StartupHookSupport)
				return;

			RunStartupHooks ();
		}

		[RequiresUnreferencedCode ("Uses reflection to access System.StartupHookProvider.")]
		static void RunStartupHooks ()
		{
			const string typeName = "System.StartupHookProvider";
			const string methodName = "ProcessStartupHooks";

			var type = typeof(object).Assembly.GetType (typeName, throwOnError: false);
			if (type is null) {
				Logger.Log (LogLevel.Warn, "DOTNET",
					$"Could not load type '{typeName}'. Skipping startup hooks.");
				return;
			}

			var method = type.GetMethod (methodName, 
				BindingFlags.NonPublic | BindingFlags.Static, null, [ typeof(string) ], null);
			if (method is null) {
				Logger.Log (LogLevel.Warn, "DOTNET",
					$"Could not load method '{typeName}.{methodName}'. Skipping startup hooks.");
				return;
			}

			// ProcessStartupHooks accepts startup hooks directly via parameter.
			// It will also read STARTUP_HOOKS from AppContext internally.
			// Pass DOTNET_STARTUP_HOOKS env var value so it works without needing AppContext setup.
			string? startupHooks = Environment.GetEnvironmentVariable ("DOTNET_STARTUP_HOOKS");
			method.Invoke (null, [ startupHooks ?? "" ]);
		}

		static void SetSynchronizationContext () =>
			SynchronizationContext.SetSynchronizationContext (Android.App.Application.SynchronizationContext);
	}
}
