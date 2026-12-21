cmake_minimum_required(VERSION 3.20)
project(PubMedXmlBenchmarks LANGUAGES C CXX)

set(CMAKE_C_STANDARD 11)
set(CMAKE_C_STANDARD_REQUIRED ON)
set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

if(NOT CMAKE_BUILD_TYPE)
    set(CMAKE_BUILD_TYPE Release CACHE STRING "Build type" FORCE)
endif()

include(FetchContent)

# Fetch pugixml v1.15 cleanly from upstream
FetchContent_Declare(
    pugixml
    GIT_REPOSITORY https://github.com/zeux/pugixml.git
    GIT_TAG        v1.15
    GIT_SHALLOW    TRUE
)
set(PUGIXML_BUILD_TESTS OFF CACHE BOOL "" FORCE)
set(PUGIXML_BUILD_SHARED_LIBS OFF CACHE BOOL "" FORCE)
set(PUGIXML_INSTALL OFF CACHE BOOL "" FORCE)
FetchContent_MakeAvailable(pugixml)

# Apply -O3 -march=native -DNDEBUG to pugixml as well in Release
if(TARGET pugixml-static)
    target_compile_options(pugixml-static PRIVATE $<$<CONFIG:Release>:-O3 -march=native -DNDEBUG>)
elseif(TARGET pugixml)
    target_compile_options(pugixml PRIVATE $<$<CONFIG:Release>:-O3 -march=native -DNDEBUG>)
endif()

find_package(LibXml2 REQUIRED)

# Common strict warnings + native tuning for our harness binaries
set(HARNESS_COMMON_FLAGS
    -Wall
    -Wextra
    -Wpedantic
    $<$<CONFIG:Release>:-O3 -march=native -DNDEBUG>
)

# pugixml C++ benchmark binary
add_executable(pugixml_bench pugixml_bench.cpp)
target_link_libraries(pugixml_bench PRIVATE pugixml::pugixml)
target_compile_options(pugixml_bench PRIVATE ${HARNESS_COMMON_FLAGS})

# libxml2 C benchmark binary
add_executable(libxml2_bench libxml2_bench.c)
target_link_libraries(libxml2_bench PRIVATE LibXml2::LibXml2)
target_compile_options(libxml2_bench PRIVATE ${HARNESS_COMMON_FLAGS})
target_link_libraries(libxml2_bench PRIVATE m)
