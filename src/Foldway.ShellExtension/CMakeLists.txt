cmake_minimum_required(VERSION 3.20)
project(FoldwayShellExtension LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)

if(MSVC)
    set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")
endif()

add_library(Foldway.ShellExtension SHARED
    DllMain.cpp
    ExplorerCommand.cpp
    ShellCacheReader.cpp
    PipeClient.cpp
    Foldway.ShellExtension.def
)

target_compile_definitions(Foldway.ShellExtension PRIVATE
    UNICODE
    _UNICODE
    WIN32_LEAN_AND_MEAN
    NOMINMAX
)

if(MSVC)
    target_compile_options(Foldway.ShellExtension PRIVATE
        /W4
        /EHsc
        /utf-8
        $<$<CONFIG:Release>:/Os>
        $<$<CONFIG:Release>:/GL>
        $<$<CONFIG:Release>:/Gy>
        $<$<CONFIG:Release>:/Oi>
    )
    target_link_options(Foldway.ShellExtension PRIVATE
        $<$<CONFIG:Release>:/LTCG>
        $<$<CONFIG:Release>:/OPT:REF>
        $<$<CONFIG:Release>:/OPT:ICF>
    )
endif()

target_link_libraries(Foldway.ShellExtension PRIVATE
    ole32
    shell32
    shlwapi
    advapi32
    uuid
)

add_executable(Foldway.ShellExtension.SmokeTest
    SmokeTest.cpp
)

target_compile_definitions(Foldway.ShellExtension.SmokeTest PRIVATE
    UNICODE
    _UNICODE
    WIN32_LEAN_AND_MEAN
    NOMINMAX
)

if(MSVC)
    target_compile_options(Foldway.ShellExtension.SmokeTest PRIVATE /W4 /EHsc /utf-8)
endif()

target_link_libraries(Foldway.ShellExtension.SmokeTest PRIVATE
    ole32
    shell32
    shlwapi
    uuid
)
