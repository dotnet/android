if(DEBUG_BUILD)
  # Convince NDK to really optimize our Debug builds. Without this, NDK's cmake toolchain definition
  # will force a -O0 on us and our "debug" build is not really for debugging of our native code but
  # rather for "debug" builds of user apps - it has extra code but it has to be as fast as possible.
  set(XA_COMPILER_FLAGS_DEBUG "-fno-limit-debug-info -O2")
  set(CMAKE_C_FLAGS_DEBUG ${XA_COMPILER_FLAGS_DEBUG})
  set(CMAKE_CXX_FLAGS_DEBUG ${XA_COMPILER_FLAGS_DEBUG})
endif()

# Sources
string(TOLOWER ${CMAKE_BUILD_TYPE} XAMARIN_NET_ANDROID_SUFFIX)
set(XAMARIN_NET_ANDROID_LIB "dotnet-android.${XAMARIN_NET_ANDROID_SUFFIX}")

set(XAMARIN_MONODROID_SOURCES
  assembly-store.cc
  host.cc
  coreclr-bootstrap.cc
  host-jni.cc
  host-shared.cc
  gc-bridge.cc
  runtime-environment.cc
  runtime-util.cc
  ../runtime-base/binary-blob-loader.cc
)

if(DEBUG_BUILD)
  list(APPEND XAMARIN_MONODROID_SOURCES
    fastdev-assemblies.cc
  )
endif()

# Build
add_library(
  ${XAMARIN_NET_ANDROID_LIB}
  SHARED ${XAMARIN_MONODROID_SOURCES}
)
strip_unneeded_elf_sections(${XAMARIN_NET_ANDROID_LIB})
set(XA_HOST_SYMBOLS_DIR "${CMAKE_LIBRARY_OUTPUT_DIRECTORY}/symbols")
set(XA_HOST_SYMBOLS "${XA_HOST_SYMBOLS_DIR}/lib${XAMARIN_NET_ANDROID_LIB}.so.debug")
add_custom_command(
  TARGET ${XAMARIN_NET_ANDROID_LIB}
  POST_BUILD
  BYPRODUCTS "${XA_HOST_SYMBOLS}"
  COMMAND ${CMAKE_COMMAND} -E make_directory "${XA_HOST_SYMBOLS_DIR}"
  COMMAND ${CMAKE_OBJCOPY} --only-keep-debug "$<TARGET_FILE:${XAMARIN_NET_ANDROID_LIB}>" "${XA_HOST_SYMBOLS}"
  VERBATIM
)
if(STRIP_DEBUG)
  add_custom_command(
    TARGET ${XAMARIN_NET_ANDROID_LIB}
    POST_BUILD
    COMMAND ${CMAKE_OBJCOPY} --strip-debug "$<TARGET_FILE:${XAMARIN_NET_ANDROID_LIB}>"
    VERBATIM
  )
endif()

macro(lib_target_options TARGET_NAME)
  target_compile_definitions(
    ${TARGET_NAME}
    PRIVATE
    HAVE_CONFIG_H
    JI_DLL_EXPORT
    JI_NO_VISIBILITY
  )

  if(DONT_INLINE)
    target_compile_definitions(
      ${TARGET_NAME}
      PRIVATE
      NO_INLINE
    )
  endif()

  if(DEBUG_BUILD AND NOT DISABLE_DEBUG)
    target_compile_definitions(
      ${TARGET_NAME}
      PRIVATE
      DEBUG
    )
  endif()

  target_compile_options(
    ${TARGET_NAME}
    PRIVATE
    ${XA_DEFAULT_SYMBOL_VISIBILITY}
    ${XA_COMMON_CXX_ARGS}
  )

  target_include_directories(
    ${TARGET_NAME} BEFORE
    PRIVATE
    ${CMAKE_CURRENT_BINARY_DIR}/include
  )

  target_include_directories(
    ${TARGET_NAME}
    SYSTEM PRIVATE
    ${SYSROOT_CXX_INCLUDE_DIR}
    ${RUNTIME_INCLUDE_DIR}
    ${NATIVE_TRACING_INCLUDE_DIRS}
  )

  target_link_directories(
    ${TARGET_NAME}
    PRIVATE
    ${NET_RUNTIME_DIR}/native
  )

  target_link_options(
    ${TARGET_NAME}
    PRIVATE
    ${XA_DEFAULT_SYMBOL_VISIBILITY}
    ${XA_CXX_DSO_LINKER_ARGS}
  )

  target_link_libraries(
    ${TARGET_NAME}
    ${SHARED_LIB_NAME}
    xa::runtime-base
    xa::pinvoke-override-precompiled
    -lSystem.IO.Compression.Native
    -landroid
    -llog
    -lcoreclr
  )
endmacro ()

lib_target_options(${XAMARIN_NET_ANDROID_LIB})
xa_add_compile_definitions(${XAMARIN_NET_ANDROID_LIB})
xa_add_include_directories(${XAMARIN_NET_ANDROID_LIB})

target_link_options(${XAMARIN_NET_ANDROID_LIB}
  PRIVATE
  -Wl,--version-script,${CMAKE_SOURCE_DIR}/clr/libdotnet-android.map.txt
  -Wl,--no-undefined-version
)
