# Android Build Command
# cmake -DCMAKE_TOOLCHAIN_FILE=/Applications/Unity/Hub/Editor/6000.0.44f1/PlaybackEngines/AndroidPlayer/NDK/build/cmake/android.toolchain.cmake \
#       -DANDROID_ABI=arm64-v8a \
#       -DANDROID_PLATFORM=android-28 \
#       -B build -DCMAKE_BUILD_TYPE=Release

cmake_minimum_required(VERSION 3.15)
project(AudioPluginBRTUnity LANGUAGES C CXX)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)

option(UNITY_PLUGIN_DEV_MODE "Use timestamped external builds + symlink for Unity" OFF)
option(BRT_HOT_RELOAD "macOS, for developing the plugin: give Unity a loader that can load newly built plugins without a restart" OFF)

# Default to MODULE (macOS bundle / Windows DLL / Android SO)
set(LIB_TYPE MODULE)

# Versioning
set(PLUGIN_VERSION_MAJOR 0)
set(PLUGIN_VERSION_MINOR 11)
set(PLUGIN_VERSION_PATCH 0)
set(PLUGIN_VERSION_SHORT "${PLUGIN_VERSION_MAJOR}.${PLUGIN_VERSION_MINOR}.${PLUGIN_VERSION_PATCH}")
set(PLUGIN_BUILD_NUMBER "0")

# Platform detection
if(APPLE)
    if(CMAKE_SYSTEM_NAME STREQUAL "iOS")
        set(LIB_TYPE STATIC)
        set(CMAKE_OSX_ARCHITECTURES "arm64" CACHE STRING "" FORCE)
        set(CMAKE_OSX_DEPLOYMENT_TARGET "18.0" CACHE STRING "" FORCE)
    else()
        # project() has already created this cache entry (empty), so a plain
        # set(... CACHE) would be ignored and the build would target the build
        # machine's macOS version. Only apply the default if none was given.
        if(NOT CMAKE_OSX_DEPLOYMENT_TARGET)
            set(CMAKE_OSX_DEPLOYMENT_TARGET "12.0" CACHE STRING "Minimum macOS deployment version" FORCE)
        endif()
        set(CMAKE_OSX_ARCHITECTURES "x86_64;arm64" CACHE STRING "" FORCE)

        configure_file(
            ${CMAKE_CURRENT_SOURCE_DIR}/platform/MacOS/Info.plist.in
            ${CMAKE_CURRENT_BINARY_DIR}/Info.plist
        )
    endif()

elseif(ANDROID)
    set(CMAKE_ANDROID_STL_TYPE c++_shared)

    set(CMAKE_C_FLAGS "${CMAKE_C_FLAGS} -D_UNITY_ANDROID -DUNITY_64")
    set(CMAKE_CXX_FLAGS "${CMAKE_CXX_FLAGS} -D_UNITY_ANDROID -DUNITY_64")

    if(CMAKE_ANDROID_ARCH_ABI STREQUAL "arm64-v8a")
        set(CMAKE_SHARED_LINKER_FLAGS "${CMAKE_SHARED_LINKER_FLAGS} -Wl,--section-start=.text=0x4000")
    endif()
endif()

# Paths
set(BRT_LIBRARY_DIR "${CMAKE_SOURCE_DIR}/lib/BRTLibrary")
set(SOFA_LIBRARY_DIR "${CMAKE_SOURCE_DIR}/lib/BRTLibrary/include/third_party_libraries/libmysofa")
set(UNITY_PACKAGE_DIR "${CMAKE_SOURCE_DIR}/../brt-unity-package")
set(PLUGIN_OUTPUT_DIR "${UNITY_PACKAGE_DIR}/Runtime/Plugins")

# DEV build output (outside Unity project, used only in UNITY_PLUGIN_DEV_MODE)
set(MACOS_BUILD_DIR "${CMAKE_BINARY_DIR}/plugin_builds")

# Platform-specific output dirs
if(WIN32)
    if(CMAKE_SIZEOF_VOID_P EQUAL 8)
        set(ARCH_DIR "x86_64")
    else()
        set(ARCH_DIR "x86")
    endif()
    set(PLUGIN_OUTPUT_DIR "${PLUGIN_OUTPUT_DIR}/${ARCH_DIR}")

elseif(APPLE AND CMAKE_SYSTEM_NAME STREQUAL "iOS")
    set(PLUGIN_OUTPUT_DIR "${PLUGIN_OUTPUT_DIR}/iOS")

elseif(APPLE)
    set(PLUGIN_OUTPUT_DIR "${PLUGIN_OUTPUT_DIR}/osx")

elseif(ANDROID)
    set(PLUGIN_OUTPUT_DIR "${PLUGIN_OUTPUT_DIR}/Android/${CMAKE_ANDROID_ARCH_ABI}")

elseif(UNIX)
    set(PLUGIN_OUTPUT_DIR "${PLUGIN_OUTPUT_DIR}/Linux")
endif()

# Sources
file(GLOB_RECURSE PROJECT_SRC CONFIGURE_DEPENDS src/*.cpp src/*.h)
list(FILTER PROJECT_SRC EXCLUDE REGEX ".*/host/.*")
list(FILTER PROJECT_SRC EXCLUDE REGEX ".*/loader/.*")

source_group(TREE "${CMAKE_SOURCE_DIR}/src" PREFIX "Source" FILES ${PROJECT_SRC})

file(GLOB_RECURSE BRT_LIBRARY
    "${BRT_LIBRARY_DIR}/include/*.hpp"
    "${BRT_LIBRARY_DIR}/include/*.h"
)
source_group(TREE "${BRT_LIBRARY_DIR}/include/" PREFIX "BRTLibrary" FILES ${BRT_LIBRARY})

# Library
add_library(AudioPluginBRTUnity ${LIB_TYPE}
    ${PROJECT_SRC}
    ${BRT_LIBRARY}
)

# Includes
target_include_directories(AudioPluginBRTUnity PRIVATE
    ${CMAKE_SOURCE_DIR}/src
    ${CMAKE_SOURCE_DIR}/src/utility
    ${CMAKE_SOURCE_DIR}/src/unity
    ${CMAKE_SOURCE_DIR}/src/wrapper
    "${BRT_LIBRARY_DIR}/include"
    "${BRT_LIBRARY_DIR}/include/third_party_libraries"
    "${BRT_LIBRARY_DIR}/include/third_party_libraries/eigen"
    "${BRT_LIBRARY_DIR}/include/third_party_libraries/boost_circular_buffer"
)

# Defines
target_compile_definitions(AudioPluginBRTUnity PUBLIC
    _3DTI_AXIS_CONVENTION_UNITY
    _3DTI_ANGLE_CONVENTION_LISTEN
)

message(STATUS "CMAKE_SYSTEM_NAME: ${CMAKE_SYSTEM_NAME}")

# -------------------------
# macOS (Bundle)
# -------------------------
if(APPLE AND CMAKE_SYSTEM_NAME STREQUAL "Darwin")

    set_target_properties(AudioPluginBRTUnity PROPERTIES
        BUNDLE TRUE
        MACOSX_BUNDLE TRUE
        MACOSX_BUNDLE_IDENTIFIER "co.uk.reactify.brt-unity"
        SUFFIX ".bundle"
        MACOSX_BUNDLE_INFO_PLIST ${CMAKE_CURRENT_BINARY_DIR}/Info.plist
        VERSION ${PLUGIN_VERSION_SHORT}
    )

    target_link_libraries(AudioPluginBRTUnity PRIVATE
        z
        "${SOFA_LIBRARY_DIR}/lib/osx/universal/libmysofa.a"
    )

    if(BRT_HOT_RELOAD)

        # Unity gets the loader (src/loader), which loads this plugin from where it's built, and loads
        # it again whenever it's rebuilt (BRT > Reload Native Plugin, or on its own). Rebuilding the
        # loader itself still needs Unity restarted.
        add_library(BRTHotReloadLoader MODULE src/loader/HotReloadLoader.cpp)
        set_target_properties(BRTHotReloadLoader PROPERTIES
            OUTPUT_NAME AudioPluginBRTUnity
            BUNDLE TRUE
            MACOSX_BUNDLE TRUE
            MACOSX_BUNDLE_IDENTIFIER "co.uk.reactify.brt-unity"
            SUFFIX ".bundle"
            MACOSX_BUNDLE_INFO_PLIST ${CMAKE_CURRENT_BINARY_DIR}/Info.plist
            LIBRARY_OUTPUT_DIRECTORY "${CMAKE_BINARY_DIR}/hot-reload-loader"
        )
        target_include_directories(BRTHotReloadLoader PRIVATE
            ${CMAKE_SOURCE_DIR}/src/unity
            ${CMAKE_SOURCE_DIR}/src/utility
            ${CMAKE_SOURCE_DIR}/src/wrapper
        )
        target_compile_definitions(BRTHotReloadLoader PRIVATE
            "BRT_HOT_RELOAD_CORE=\"$<TARGET_FILE:AudioPluginBRTUnity>\""
        )
        # Replaced rather than overwritten: Unity may have the old one loaded
        add_custom_command(TARGET BRTHotReloadLoader POST_BUILD
            COMMAND ${CMAKE_COMMAND} -E rm -rf "${PLUGIN_OUTPUT_DIR}/AudioPluginBRTUnity.bundle"
            COMMAND ${CMAKE_COMMAND} -E copy_directory
                "$<TARGET_BUNDLE_DIR:BRTHotReloadLoader>"
                "${PLUGIN_OUTPUT_DIR}/AudioPluginBRTUnity.bundle"
            COMMAND codesign --force --deep --sign - "${PLUGIN_OUTPUT_DIR}/AudioPluginBRTUnity.bundle"
        )
        add_dependencies(AudioPluginBRTUnity BRTHotReloadLoader)

        # The plugin stays where it's built. Functions C# calls that the loader doesn't forward are reported.
        add_custom_command(TARGET AudioPluginBRTUnity POST_BUILD
            COMMAND ${CMAKE_COMMAND}
                -DPLUGIN=$<TARGET_FILE:AudioPluginBRTUnity>
                -DLOADER=$<TARGET_FILE:BRTHotReloadLoader>
                -P ${CMAKE_SOURCE_DIR}/cmake/check_hot_reload_exports.cmake
        )

    elseif(UNITY_PLUGIN_DEV_MODE)

        add_custom_command(TARGET AudioPluginBRTUnity POST_BUILD
            COMMAND ${CMAKE_SOURCE_DIR}/cmake/post_build_macos.sh
                "$<TARGET_BUNDLE_DIR:AudioPluginBRTUnity>"
                "${MACOS_BUILD_DIR}"
                "${PLUGIN_OUTPUT_DIR}"
        )

    else()

        add_custom_command(TARGET AudioPluginBRTUnity POST_BUILD
            COMMAND ${CMAKE_COMMAND} -E copy_directory
                "$<TARGET_BUNDLE_DIR:AudioPluginBRTUnity>"
                "${PLUGIN_OUTPUT_DIR}/AudioPluginBRTUnity.bundle"
        )

    endif()

# -------------------------
# iOS (Static Library)
# -------------------------
elseif(APPLE AND CMAKE_SYSTEM_NAME STREQUAL "iOS")

    target_link_libraries(AudioPluginBRTUnity PRIVATE
        z
        "${CMAKE_SOURCE_DIR}/lib/libmysofa/ios/ARM64/${CMAKE_BUILD_TYPE}/libmysofa.a"
    )

    add_custom_command(TARGET AudioPluginBRTUnity POST_BUILD
        COMMAND ${CMAKE_COMMAND} -E make_directory ${PLUGIN_OUTPUT_DIR}
        COMMAND ${CMAKE_COMMAND} -E copy
            "$<TARGET_FILE:AudioPluginBRTUnity>"
            "${PLUGIN_OUTPUT_DIR}/libAudioPluginBRTUnity.a"
    )

# -------------------------
# Windows
# -------------------------
elseif(WIN32)

    target_link_directories(AudioPluginBRTUnity PRIVATE
        "${SOFA_LIBRARY_DIR}/lib/vs/x64"
    )

    target_link_libraries(AudioPluginBRTUnity PRIVATE
        mysofa
        $<$<CONFIG:Debug>:zlibstaticd>
        $<$<CONFIG:Release>:zlibstatic>
    )

    add_custom_command(TARGET AudioPluginBRTUnity POST_BUILD
        COMMAND ${CMAKE_COMMAND} -E copy
            "$<TARGET_FILE:AudioPluginBRTUnity>"
            "${PLUGIN_OUTPUT_DIR}/AudioPluginBRTUnity.dll"
    )

# -------------------------
# Android
# -------------------------
elseif(CMAKE_SYSTEM_NAME STREQUAL "Android")

    message(STATUS "Android API Level: ${ANDROID_NATIVE_API_LEVEL}")
    message(STATUS "Android ABI: ${ANDROID_ABI}")

    target_link_directories(AudioPluginBRTUnity PRIVATE
        "${CMAKE_SOURCE_DIR}/lib/libmysofa/android/ARM64/${CMAKE_BUILD_TYPE}"
    )

    target_link_libraries(AudioPluginBRTUnity PRIVATE
        mysofa
        z
    )

    # 16 KB page alignment, required by Google Play for apps targeting Android 15+.
    # (Set on the target: CMAKE_SHARED_LINKER_FLAGS does not apply to MODULE libraries.)
    target_link_options(AudioPluginBRTUnity PRIVATE
        "-Wl,-z,max-page-size=16384"
    )

    # The NDK compiles with -g in every configuration, so ship a stripped copy
    # of release builds (~20x smaller). The unstripped library stays in the
    # build directory for symbolicating crashes.
    if(CMAKE_BUILD_TYPE MATCHES "^(Release|MinSizeRel)$")
        add_custom_command(TARGET AudioPluginBRTUnity POST_BUILD
            COMMAND ${CMAKE_COMMAND} -E make_directory ${PLUGIN_OUTPUT_DIR}
            COMMAND ${CMAKE_STRIP} --strip-unneeded
                $<TARGET_FILE:AudioPluginBRTUnity>
                -o ${PLUGIN_OUTPUT_DIR}/$<TARGET_FILE_NAME:AudioPluginBRTUnity>
        )
    else()
        add_custom_command(TARGET AudioPluginBRTUnity POST_BUILD
            COMMAND ${CMAKE_COMMAND} -E make_directory ${PLUGIN_OUTPUT_DIR}
            COMMAND ${CMAKE_COMMAND} -E copy
                $<TARGET_FILE:AudioPluginBRTUnity>
                ${PLUGIN_OUTPUT_DIR}
        )
    endif()

endif()

# =========================================================
# DESKTOP HOST (PortAudio)
# =========================================================

option(BUILD_DESKTOP_HOST "Build PortAudio desktop host" ON)

if(BUILD_DESKTOP_HOST AND NOT ANDROID AND NOT (APPLE AND CMAKE_SYSTEM_NAME STREQUAL "iOS"))

    # Homebrew include/lib (macOS)
    if(APPLE)
        include_directories(/opt/homebrew/include)
        link_directories(/opt/homebrew/lib)
    endif()

    file(GLOB_RECURSE HOST_SRC CONFIGURE_DEPENDS
        src/host/*.cpp
        src/host/*.h
    )

    add_executable(AudioPluginBRTUnityHost
        ${PROJECT_SRC}
        ${HOST_SRC}
    )

    if(APPLE)

        if(CMAKE_HOST_SYSTEM_PROCESSOR STREQUAL "arm64")
            set(HOST_ARCH arm64)
        else()
            set(HOST_ARCH x86_64)
        endif()

        set_target_properties(AudioPluginBRTUnityHost PROPERTIES
            OSX_ARCHITECTURES "${HOST_ARCH}"
        )

    endif()

    target_include_directories(AudioPluginBRTUnityHost PRIVATE
        ${CMAKE_SOURCE_DIR}/src
        ${CMAKE_SOURCE_DIR}/src/utility
        ${CMAKE_SOURCE_DIR}/src/unity
        ${CMAKE_SOURCE_DIR}/src/wrapper
        "${BRT_LIBRARY_DIR}/include"
        "${BRT_LIBRARY_DIR}/include/third_party_libraries"
        "${BRT_LIBRARY_DIR}/include/third_party_libraries/eigen"
        "${BRT_LIBRARY_DIR}/include/third_party_libraries/boost_circular_buffer"
    )

    target_compile_definitions(AudioPluginBRTUnityHost PRIVATE
        HOST_BUILD
        _3DTI_AXIS_CONVENTION_UNITY
        _3DTI_ANGLE_CONVENTION_LISTEN
    )

    target_link_libraries(AudioPluginBRTUnityHost PRIVATE
        portaudio
        z
    )

    if(APPLE)
        target_link_libraries(AudioPluginBRTUnityHost PRIVATE
            "-framework CoreAudio"
            "-framework AudioToolbox"
            "-framework AudioUnit"
            "-framework CoreFoundation"
            "${SOFA_LIBRARY_DIR}/lib/osx/universal/libmysofa.a"
        )
    endif()

endif()