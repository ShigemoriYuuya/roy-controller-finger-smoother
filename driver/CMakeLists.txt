# File: driver/CMakeLists.txt
cmake_minimum_required(VERSION 3.20)
project(finger_smoother LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_POLICY_VERSION_MINIMUM 3.5)

# SteamVR (vrserver.exe) is a 64-bit process and cannot load a 32-bit build
if(NOT CMAKE_SIZEOF_VOID_P EQUAL 8)
    message(FATAL_ERROR "64-bit build required. Pass -A x64 to cmake.")
endif()

# Static CRT (/MT, /MTd) so the DLL loads even without the VC++ runtime installed.
# CMP0091 defaults to NEW so the same setting also applies to MinHook's CMakeLists
# (which uses an old cmake_minimum_required).
set(CMAKE_POLICY_DEFAULT_CMP0091 NEW)
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")

include(FetchContent)

# --- Single-header dependencies (avoids building OpenVR itself) ---
# Fresh downloads and cached files are both checked against a pinned SHA-256, which also
# catches a 404/503 HTML error page saved with status 0.
function(verify_header_or_remove path sha256)
    if(EXISTS "${path}")
        file(SHA256 "${path}" _actual)
        if(NOT _actual STREQUAL sha256)
            message(WARNING "${path} has SHA-256 ${_actual}, expected ${sha256}. Removing cached file.")
            file(REMOVE "${path}")
        endif()
    endif()
endfunction()
set(THIRD_PARTY_INC "${CMAKE_BINARY_DIR}/third_party/include")
file(MAKE_DIRECTORY "${THIRD_PARTY_INC}/nlohmann")

set(OPENVR_DRIVER_H "${THIRD_PARTY_INC}/openvr_driver.h")
set(OPENVR_DRIVER_H_SHA256 2e3425f0db51c9918092f1e9eb59aad9da662d3f9d404ef66030c89b0d82e6ef)
verify_header_or_remove("${OPENVR_DRIVER_H}" "${OPENVR_DRIVER_H_SHA256}")
if(NOT EXISTS "${OPENVR_DRIVER_H}")
    message(STATUS "Downloading openvr_driver.h (v2.12.14)...")
    file(DOWNLOAD
        "https://raw.githubusercontent.com/ValveSoftware/openvr/v2.12.14/headers/openvr_driver.h"
        "${OPENVR_DRIVER_H}"
        TLS_VERIFY ON
        STATUS OPENVR_DL_STATUS
    )
    list(GET OPENVR_DL_STATUS 0 OPENVR_DL_CODE)
    if(NOT OPENVR_DL_CODE EQUAL 0)
        file(REMOVE "${OPENVR_DRIVER_H}")
        message(FATAL_ERROR "Failed to download openvr_driver.h: ${OPENVR_DL_STATUS}")
    endif()
    verify_header_or_remove("${OPENVR_DRIVER_H}" "${OPENVR_DRIVER_H_SHA256}")
    if(NOT EXISTS "${OPENVR_DRIVER_H}")
        message(FATAL_ERROR "Downloaded openvr_driver.h does not match the pinned SHA-256.")
    endif()
endif()

set(NLOHMANN_JSON_HPP "${THIRD_PARTY_INC}/nlohmann/json.hpp")
set(NLOHMANN_JSON_HPP_SHA256 9bea4c8066ef4a1c206b2be5a36302f8926f7fdc6087af5d20b417d0cf103ea6)
verify_header_or_remove("${NLOHMANN_JSON_HPP}" "${NLOHMANN_JSON_HPP_SHA256}")
if(NOT EXISTS "${NLOHMANN_JSON_HPP}")
    message(STATUS "Downloading nlohmann/json.hpp (v3.11.3)...")
    file(DOWNLOAD
        "https://github.com/nlohmann/json/releases/download/v3.11.3/json.hpp"
        "${NLOHMANN_JSON_HPP}"
        TLS_VERIFY ON
        STATUS JSON_DL_STATUS
    )
    list(GET JSON_DL_STATUS 0 JSON_DL_CODE)
    if(NOT JSON_DL_CODE EQUAL 0)
        file(REMOVE "${NLOHMANN_JSON_HPP}")
        message(FATAL_ERROR "Failed to download nlohmann/json.hpp: ${JSON_DL_STATUS}")
    endif()
    verify_header_or_remove("${NLOHMANN_JSON_HPP}" "${NLOHMANN_JSON_HPP_SHA256}")
    if(NOT EXISTS "${NLOHMANN_JSON_HPP}")
        message(FATAL_ERROR "Downloaded nlohmann/json.hpp does not match the pinned SHA-256.")
    endif()
endif()

# --- MinHook v1.3.4 (pinned by commit: a tag can be moved) ---
FetchContent_Declare(
    minhook
    GIT_REPOSITORY https://github.com/TsudaKageyu/minhook.git
    GIT_TAG        c3fcafdc10146beb5919319d0683e44e3c30d537  # v1.3.4
)
FetchContent_MakeAvailable(minhook)

add_library(driver_roy_finger_smoother SHARED
    src/driver_finger_smoother.cpp
)

target_include_directories(driver_roy_finger_smoother PRIVATE
    "${THIRD_PARTY_INC}"
    "${CMAKE_SOURCE_DIR}/../shared"
)

if(MSVC)
    target_compile_options(driver_roy_finger_smoother PRIVATE /utf-8)
endif()

target_link_libraries(driver_roy_finger_smoother PRIVATE
    minhook
    Shell32
    Ole32
)

# Reproducible release binaries: no timestamp, and no local PDB path embedded in the DLL.
if(MSVC)
    target_link_options(driver_roy_finger_smoother PRIVATE
        $<$<CONFIG:Release>:/BREPRO>
        $<$<CONFIG:Release>:/PDBALTPATH:%_PDB%>
    )
endif()

# Release configurations go to build/roy_finger_smoother (the folder registered with SteamVR);
# Debug goes to build/debug/roy_finger_smoother so it never collides with it.
set(DRIVER_OUT_DIR "${CMAKE_BINARY_DIR}/roy_finger_smoother")
set(DRIVER_BIN_DIR "${DRIVER_OUT_DIR}/bin/win64")
set(DRIVER_DEBUG_OUT_DIR "${CMAKE_BINARY_DIR}/debug/roy_finger_smoother")
set(DRIVER_DEBUG_BIN_DIR "${DRIVER_DEBUG_OUT_DIR}/bin/win64")

set_target_properties(driver_roy_finger_smoother PROPERTIES
    PREFIX ""
    RUNTIME_OUTPUT_DIRECTORY "${DRIVER_BIN_DIR}"
    RUNTIME_OUTPUT_DIRECTORY_DEBUG "${DRIVER_DEBUG_BIN_DIR}"
    RUNTIME_OUTPUT_DIRECTORY_RELEASE "${DRIVER_BIN_DIR}"
    RUNTIME_OUTPUT_DIRECTORY_RELWITHDEBINFO "${DRIVER_BIN_DIR}"
    RUNTIME_OUTPUT_DIRECTORY_MINSIZEREL "${DRIVER_BIN_DIR}"
)

foreach(_out_dir IN ITEMS "${DRIVER_OUT_DIR}" "${DRIVER_DEBUG_OUT_DIR}")
    configure_file(
        "${CMAKE_SOURCE_DIR}/resources/driver.vrdrivermanifest"
        "${_out_dir}/driver.vrdrivermanifest"
        COPYONLY
    )
endforeach()
