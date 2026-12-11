# fifastreet - ReXGlue Recompiled Project
#
# SDK boilerplate lives in generated/rexglue.cmake.

cmake_minimum_required(VERSION 3.25)
if(APPLE)
    project(fifastreet LANGUAGES C CXX OBJC OBJCXX)
else()
    project(fifastreet LANGUAGES CXX)
endif()

set(CMAKE_CXX_STANDARD 23)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

include(generated/rexglue.cmake)

# Sources
set(FIFASTREET_SOURCES
    src/main.cpp
    src/default_hooks.cpp
)

if(WIN32)
    enable_language(RC)
    add_executable(fifastreet WIN32 ${FIFASTREET_SOURCES})
    target_sources(fifastreet PRIVATE src/fifastreet.rc)

    if(CMAKE_CXX_COMPILER_ID MATCHES "Clang")
        set_source_files_properties(src/fifastreet.rc PROPERTIES
            COMPILE_OPTIONS "/nologo"
        )
        target_include_directories(fifastreet PRIVATE
            "${CMAKE_CURRENT_SOURCE_DIR}/src"
        )
    endif()
else()
    add_executable(fifastreet ${FIFASTREET_SOURCES})
endif()

rexglue_setup_target(fifastreet GPU_PLUGINS xenos)
target_include_directories(fifastreet PRIVATE src)

# The source SDK keeps ImGui private to rexruntime; its public UI headers
# still require the include directory when compiling the host application.
# Propagate headers only, keeping the ImGui objects in the shared runtime.
if(TARGET imgui::imgui)
    target_include_directories(fifastreet PRIVATE
        $<TARGET_PROPERTY:imgui::imgui,INTERFACE_INCLUDE_DIRECTORIES>)
endif()

# Guest SIMD code must be optimized even when using the debug runtime. Keep
# debug symbols and checked runtime libraries while avoiding unoptimized SIMD
# wrappers in the game and its separately compiled DLL.
if(CMAKE_CXX_COMPILER_ID MATCHES "Clang|GNU")
    target_compile_options(fifastreet PRIVATE -O2)
    if(TARGET fifastreet_recomp)
        target_compile_options(fifastreet_recomp PRIVATE -O2)
    endif()
endif()

# FIFA Street DLL-specific kernel stubs.
if(TARGET fifastreet_fifadllzf_xex)
    if(CMAKE_CXX_COMPILER_ID MATCHES "Clang|GNU")
        target_compile_options(fifastreet_fifadllzf_xex PRIVATE -O2)
    endif()
    target_sources(fifastreet_fifadllzf_xex PRIVATE
        src/stubs.cpp
        src/native_libc_hooks.cpp
    )
endif()

# World Tour competition engine DLL. Keep it optimized, but do not attach
# fifadllzf-specific stubs to this independent guest module.
if(TARGET fifastreet_FootballCompEngzf_xex)
    if(CMAKE_CXX_COMPILER_ID MATCHES "Clang|GNU")
        target_compile_options(fifastreet_FootballCompEngzf_xex PRIVATE -O2)
    endif()
endif()

# Registration tables (several MB of one-time SetFunction calls) take 30+ minutes
# to optimize at -O2 in Clang for zero runtime gain; compile them at -O0.
if(CMAKE_CXX_COMPILER_ID MATCHES "Clang|GNU")
    foreach(_reg_file IN ITEMS
        generated/default/fifastreet_register.cpp
        generated/default/fifastreet_init.cpp
        generated/fifadllzf_xex/fifastreet_register.cpp
        generated/fifadllzf_xex/fifastreet_init.cpp
        generated/FootballCompEngzf_xex/fifastreet_register.cpp
        generated/FootballCompEngzf_xex/fifastreet_init.cpp
    )
        if(EXISTS "${CMAKE_CURRENT_SOURCE_DIR}/${_reg_file}")
            set_source_files_properties("${CMAKE_CURRENT_SOURCE_DIR}/${_reg_file}"
                PROPERTIES
                    SKIP_PRECOMPILE_HEADERS ON
                    COMPILE_OPTIONS "-O0"
            )
        endif()
    endforeach()
endif()

if(APPLE)
    foreach(_t IN ITEMS fifastreet fifastreet_fifadllzf_xex fifastreet_FootballCompEngzf_xex)
        if(TARGET ${_t})
            set_target_properties(${_t} PROPERTIES
                BUILD_RPATH "@loader_path;@executable_path"
                INSTALL_RPATH "@loader_path;@executable_path"
            )
        endif()
    endforeach()
endif()
