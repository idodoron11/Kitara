# Kitara's native wrapper: one shared library per OS (kitara_audio) plus its C test program.
# Build it with the one preset:  cmake --workflow --preset default   (from native/)
# The library lands in native/build/default/bin/, where Kitara.Audio picks it up.
cmake_minimum_required(VERSION 3.25)
project(kitara_native C)

set(CMAKE_C_STANDARD 11)
set(CMAKE_C_STANDARD_REQUIRED ON)
set(CMAKE_POSITION_INDEPENDENT_CODE ON)
set(CMAKE_C_VISIBILITY_PRESET hidden)
if(MSVC)
  # The ring uses C11 <stdatomic.h>, which MSVC still gates behind this switch.
  add_compile_options(/experimental:c11atomics)
endif()

# One output folder for every generator (the trailing generator expression stops
# multi-config generators from adding a per-configuration subfolder).
set(KITARA_BIN_DIR "${CMAKE_BINARY_DIR}/bin")
set(CMAKE_RUNTIME_OUTPUT_DIRECTORY "${KITARA_BIN_DIR}$<0:>")
set(CMAKE_LIBRARY_OUTPUT_DIRECTORY "${KITARA_BIN_DIR}$<0:>")
set(CMAKE_ARCHIVE_OUTPUT_DIRECTORY "${CMAKE_BINARY_DIR}/lib$<0:>")

# Third-party sources, pinned by tag and SHA-256. SOURCE_SUBDIR points at a folder that does not
# exist, so their own CMake projects are not added; Kitara compiles the files it needs itself.
include(FetchContent)
FetchContent_Declare(miniaudio
  URL https://github.com/mackron/miniaudio/archive/refs/tags/0.11.26.tar.gz
  URL_HASH SHA256=838ba55a21c9142adf7b76bdc4351e5cd8b7ae128f46b25ec25f94ae9969c600
  SOURCE_SUBDIR kitara-no-cmake)
FetchContent_Declare(libebur128
  URL https://github.com/jiixyj/libebur128/archive/refs/tags/v1.2.6.tar.gz
  URL_HASH SHA256=baa7fc293a3d4651e244d8022ad03ab797ca3c2ad8442c43199afe8059faa613
  SOURCE_SUBDIR kitara-no-cmake)
FetchContent_MakeAvailable(miniaudio libebur128)

# Everything includes the changed copy.
include(cmake/patch_miniaudio.cmake)
set_property(DIRECTORY APPEND PROPERTY CMAKE_CONFIGURE_DEPENDS cmake/patch_miniaudio.cmake)
set(KITARA_MINIAUDIO_DIR "${CMAKE_BINARY_DIR}/miniaudio")
kitara_patch_miniaudio("${miniaudio_SOURCE_DIR}/miniaudio.h" "${KITARA_MINIAUDIO_DIR}/miniaudio.h")

# Everything except the exported entry points is compiled once and shared by the library and the
# test program, so the tests exercise the same objects that ship.
add_library(kitara_audio_objects OBJECT
  src/ka_ring.c
  src/ka_deck.c
  src/ka_gain.c
  src/ka_fade.c
  src/ka_crossfade.c
  src/ka_equaliser.c
  src/ka_convert.c
  src/ka_cards.c
  src/ka_devices.c
  src/ka_output.c
  src/miniaudio_impl.c)
target_include_directories(kitara_audio_objects PUBLIC include src "${KITARA_MINIAUDIO_DIR}")
target_compile_definitions(kitara_audio_objects PRIVATE KA_BUILDING)

# libebur128 (unused until milestone 06), compiled into the same library.
add_library(ebur128_objects OBJECT "${libebur128_SOURCE_DIR}/ebur128/ebur128.c")
target_include_directories(ebur128_objects PUBLIC "${libebur128_SOURCE_DIR}/ebur128")
if(WIN32)
  # libebur128 needs BSD sys/queue.h, which Windows lacks; it ships its own copy.
  target_include_directories(ebur128_objects PRIVATE "${libebur128_SOURCE_DIR}/ebur128/queue")
  target_compile_definitions(ebur128_objects PRIVATE _USE_MATH_DEFINES _CRT_SECURE_NO_WARNINGS)
endif()
if(MSVC)
  # Without SSE (Windows arm64) ebur128.c reaches a #warning about its portable flush-to-zero path.
  # MSVC accepts #warning only in C23 mode and reports it as C5295; that path is correct, so silence it.
  set_target_properties(ebur128_objects PROPERTIES C_STANDARD 23)
  target_compile_options(ebur128_objects PRIVATE /wd5295)
endif()

set(KITARA_SYSTEM_LIBS)
if(WIN32)
  list(APPEND KITARA_SYSTEM_LIBS ole32)
elseif(APPLE)
  list(APPEND KITARA_SYSTEM_LIBS "-framework CoreFoundation" "-framework CoreAudio" "-framework AudioToolbox")
elseif(UNIX)
  find_package(Threads REQUIRED)
  list(APPEND KITARA_SYSTEM_LIBS Threads::Threads ${CMAKE_DL_LIBS} m)
endif()

add_library(kitara_audio SHARED $<TARGET_OBJECTS:kitara_audio_objects> $<TARGET_OBJECTS:ebur128_objects>)
target_link_libraries(kitara_audio PRIVATE ${KITARA_SYSTEM_LIBS})

enable_testing()
add_executable(kitara_audio_tests tests/kitara_audio_tests.c tests/ring_with_steps.c $<TARGET_OBJECTS:kitara_audio_objects>)
target_include_directories(kitara_audio_tests PRIVATE include src "${KITARA_MINIAUDIO_DIR}")
# The test program links the wrapper's objects directly, not the DLL: no dllimport.
target_compile_definitions(kitara_audio_tests PRIVATE KA_BUILDING)
target_link_libraries(kitara_audio_tests PRIVATE ${KITARA_SYSTEM_LIBS})
add_test(NAME kitara_audio_tests COMMAND kitara_audio_tests)

if(UNIX AND NOT APPLE)
  # Exclusive mode on Linux, with stand-ins for ALSA and PulseAudio. miniaudio loads those libraries by name, and gets the ones
  # that the program is linked to. They have a folder of their own, where nothing else finds them.
  set(KITARA_FAKES_DIR "${CMAKE_BINARY_DIR}/test-fakes")
  add_library(kitara_fake_alsa SHARED tests/fake_alsa.c)
  set_target_properties(kitara_fake_alsa PROPERTIES OUTPUT_NAME asound SOVERSION 2)
  add_library(kitara_fake_pulse SHARED tests/fake_pulse.c)
  set_target_properties(kitara_fake_pulse PROPERTIES OUTPUT_NAME pulse SOVERSION 0)
  set_target_properties(kitara_fake_alsa kitara_fake_pulse PROPERTIES
    C_VISIBILITY_PRESET default LIBRARY_OUTPUT_DIRECTORY "${KITARA_FAKES_DIR}")
  add_executable(kitara_alsa_tests tests/alsa_tests.c $<TARGET_OBJECTS:kitara_audio_objects>)
  target_include_directories(kitara_alsa_tests PRIVATE include src "${KITARA_MINIAUDIO_DIR}")
  target_compile_definitions(kitara_alsa_tests PRIVATE KA_BUILDING)
  target_link_libraries(kitara_alsa_tests PRIVATE kitara_fake_alsa kitara_fake_pulse ${KITARA_SYSTEM_LIBS})
  add_test(NAME kitara_alsa_tests COMMAND kitara_alsa_tests)
  set_tests_properties(kitara_alsa_tests PROPERTIES TIMEOUT 120)
endif()
