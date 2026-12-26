add_executable(inputsplit-native-tests test_main.cpp)
inputsplit_common_options(inputsplit-native-tests)
target_include_directories(inputsplit-native-tests PRIVATE "${CMAKE_CURRENT_SOURCE_DIR}/../common")
add_test(NAME native-protocol COMMAND inputsplit-native-tests)
