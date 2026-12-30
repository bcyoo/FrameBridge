cmake_minimum_required(VERSION 3.20)
project(framecore LANGUAGES CXX)
set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
add_library(framecore SHARED tiles.cpp jpeg.cpp)
include(jpeg.cmake)
if(MSVC)
    target_compile_options(framecore PRIVATE /utf-8)
    # Some JDKs load an older bundled MSVC runtime before the JNI library.
    target_compile_definitions(framecore PUBLIC _DISABLE_CONSTEXPR_MUTEX_CONSTRUCTOR)
endif()
if(WIN32)
    target_sources(framecore PRIVATE desktop.cpp windows/graphics.cpp windows/wgc.cpp)
    target_link_libraries(framecore PRIVATE d3d11 dxgi gdi32 user32 windowsapp)
elseif(ANDROID)
    target_sources(framecore PRIVATE bridge.cpp)
    # The unoptimised NEON intrinsics in a debug APK obscure the real cost of the scan.
    target_compile_options(framecore PRIVATE -O2)
endif()
if(NOT ANDROID)
    enable_testing()
    add_executable(frame_tests tests.cpp)
    target_link_libraries(frame_tests PRIVATE framecore)
    add_test(NAME frame_lifetime COMMAND frame_tests)
endif()

# Exercise the actual Java/JNI boundary with a host JVM, without a phone or emulator.
if(WIN32 AND DEFINED ENV{JAVA_HOME})
    file(TO_CMAKE_PATH "$ENV{JAVA_HOME}" jdk)
    if(EXISTS "${jdk}/include/jni.h" AND EXISTS "${jdk}/bin/javac.exe")
        set(android "${CMAKE_CURRENT_SOURCE_DIR}/../android")
        set(classes "${CMAKE_CURRENT_BINARY_DIR}/classes")
        target_sources(framecore PRIVATE bridge.cpp)
        target_include_directories(framecore PRIVATE "${jdk}/include" "${jdk}/include/win32")
        add_custom_target(host_java ALL
            # Run on the same host JDK that compiled the checks, including JDK 8 on older runners.
            COMMAND "${CMAKE_COMMAND}" -E make_directory "${classes}"
            COMMAND "${jdk}/bin/javac.exe" -encoding UTF-8 -d "${classes}"
                "${android}/src/main/java/lab/frame/NativeFrameBridge.java"
                "${android}/checks/lab/frame/PlaneChecks.java"
                "${android}/checks/lab/frame/BridgeChecks.java" VERBATIM)
        add_test(NAME host_jni COMMAND "${jdk}/bin/java.exe"
            "-Djava.library.path=$<TARGET_FILE_DIR:framecore>" -cp "${classes}" lab.frame.BridgeChecks)
    endif()
endif()
