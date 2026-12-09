cmake_minimum_required(VERSION 3.20)
project(ContextConvertNative LANGUAGES CXX)

set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")

if(CMAKE_CXX_COMPILER_ID STREQUAL "Clang" AND MSVC)
    add_compile_definitions(_ALLOW_COMPILER_AND_STL_VERSION_MISMATCH)
endif()

if(NOT WIN32)
    message(FATAL_ERROR "ContextConvertNative only builds on Windows.")
endif()

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)

add_library(ContextConvertMenu SHARED
    src/menu_extension.cpp
    ContextConvertMenu.def
)
target_compile_definitions(ContextConvertMenu PRIVATE UNICODE _UNICODE WIN32_LEAN_AND_MEAN NOMINMAX WINVER=0x0A00 _WIN32_WINNT=0x0A00)
target_compile_options(ContextConvertMenu PRIVATE /W4 /permissive- /EHsc)
target_link_libraries(ContextConvertMenu PRIVATE ole32 shell32 shlwapi user32 uuid)
set_target_properties(ContextConvertMenu PROPERTIES OUTPUT_NAME "ContextConvertMenu")

include(CTest)
if(BUILD_TESTING)
    add_executable(contextconvert_native_smoke
        tests/native_smoke.cpp
    )
    set_target_properties(contextconvert_native_smoke PROPERTIES
        RUNTIME_OUTPUT_DIRECTORY "${CMAKE_BINARY_DIR}/native-smoke"
    )
    target_compile_definitions(contextconvert_native_smoke PRIVATE UNICODE _UNICODE WIN32_LEAN_AND_MEAN NOMINMAX WINVER=0x0A00 _WIN32_WINNT=0x0A00)
    target_compile_options(contextconvert_native_smoke PRIVATE /W4 /permissive- /EHsc)
    target_link_libraries(contextconvert_native_smoke PRIVATE ole32 shell32 shlwapi user32 uuid)

    add_executable(contextconvert_worker_stub tests/worker_stub.cpp)
    set_target_properties(contextconvert_worker_stub PROPERTIES
        RUNTIME_OUTPUT_DIRECTORY "${CMAKE_BINARY_DIR}/native-smoke"
    )
    target_compile_definitions(contextconvert_worker_stub PRIVATE UNICODE _UNICODE WIN32_LEAN_AND_MEAN NOMINMAX)
    set_target_properties(contextconvert_worker_stub PROPERTIES OUTPUT_NAME "ContextConvert")

    add_dependencies(contextconvert_native_smoke contextconvert_worker_stub ContextConvertMenu)
    add_custom_command(TARGET contextconvert_native_smoke POST_BUILD
        COMMAND ${CMAKE_COMMAND} -E copy_if_different
            $<TARGET_FILE:ContextConvertMenu>
            $<TARGET_FILE_DIR:contextconvert_native_smoke>/ContextConvertMenu.dll
    )
    add_test(NAME contextconvert_native_smoke
        COMMAND contextconvert_native_smoke
            $<TARGET_FILE_DIR:contextconvert_native_smoke>/ContextConvertMenu.dll
    )
    set_tests_properties(contextconvert_native_smoke PROPERTIES
        WORKING_DIRECTORY "$<TARGET_FILE_DIR:ContextConvertMenu>"
    )
endif()
