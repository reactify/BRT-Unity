# Reports functions the plugin exports that the hot reload loader doesn't (see src/loader): C# can't
# call them through the loader until it forwards them, and Unity is restarted with it.
execute_process(COMMAND nm -gU -arch arm64 "${PLUGIN}" OUTPUT_VARIABLE pluginSymbols)
execute_process(COMMAND nm -gU -arch arm64 "${LOADER}" OUTPUT_VARIABLE loaderSymbols)
string(REGEX MATCHALL "_(BRT[A-Z][A-Za-z0-9]*|SetLogCallback|UnityGetAudioEffectDefinitions)\n" exported "${pluginSymbols}")
foreach(symbol ${exported})
    string(STRIP "${symbol}" symbol)
    if(NOT loaderSymbols MATCHES "${symbol}\n")
        message(WARNING "The hot reload loader doesn't forward ${symbol}: add it to src/loader/HotReloadLoader.cpp")
    endif()
endforeach()
