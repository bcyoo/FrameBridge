# libjpeg-turbo requires a stand-alone build. Keep each ABI's outputs separate.
include(ExternalProject)
set(FB_JPEG_ARCHIVE "https://github.com/libjpeg-turbo/libjpeg-turbo/releases/download/3.2.2/libjpeg-turbo-3.2.2.tar.gz"
    CACHE STRING "Upstream URL or a local copy of the same source archive")
if(DEFINED ENV{FB_JPEG_ARCHIVE})
    file(TO_CMAKE_PATH "$ENV{FB_JPEG_ARCHIVE}" FB_JPEG_ARCHIVE)
endif()
set(jpeg_dir "${CMAKE_CURRENT_BINARY_DIR}/tj")
set(jpeg_flags -DCMAKE_POSITION_INDEPENDENT_CODE=ON -DCMAKE_BUILD_TYPE=Release
    -DENABLE_STATIC=ON -DENABLE_SHARED=OFF -DWITH_TOOLS=OFF -DWITH_SIMD=OFF)
if(MSVC)
    list(APPEND jpeg_flags -DWITH_CRT_DLL=ON)
    set(jpeg_lib "${jpeg_dir}/bin/Release/turbojpeg-static.lib")
else()
    set(jpeg_lib "${jpeg_dir}/bin/libturbojpeg.a")
endif()
if(ANDROID)
    list(APPEND jpeg_flags "-DCMAKE_TOOLCHAIN_FILE=${CMAKE_TOOLCHAIN_FILE}"
        "-DANDROID_ABI=${ANDROID_ABI}" "-DANDROID_PLATFORM=android-${CMAKE_SYSTEM_VERSION}"
        "-DCMAKE_MAKE_PROGRAM=${CMAKE_MAKE_PROGRAM}")
endif()
if(POLICY CMP0135)
    cmake_policy(SET CMP0135 NEW)
endif()
ExternalProject_Add(jpeg_build
    PREFIX "${jpeg_dir}" SOURCE_DIR "${jpeg_dir}/source" BINARY_DIR "${jpeg_dir}/bin"
    URL "${FB_JPEG_ARCHIVE}"
    URL_HASH SHA256=6d47c2b56790451c118a7a5d6a905c7a0f0ca51ba7adeaf5321f576d95ed385a
    TLS_VERIFY ON TIMEOUT 180
    CMAKE_ARGS ${jpeg_flags}
    BUILD_COMMAND "${CMAKE_COMMAND}" --build . --config Release --target turbojpeg-static --parallel 4
    BUILD_BYPRODUCTS "${jpeg_lib}" INSTALL_COMMAND "")
add_dependencies(framecore jpeg_build)
target_include_directories(framecore PRIVATE "${jpeg_dir}/source/src")
target_link_libraries(framecore PRIVATE "${jpeg_lib}")
