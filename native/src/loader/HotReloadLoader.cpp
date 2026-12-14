//
//  HotReloadLoader.cpp
//  AudioPluginBRTUnity
//
//  For developing the native plugin only (the BRT_HOT_RELOAD CMake option, macOS): built as the
//  bundle Unity loads, in place of the plugin, it loads the plugin from a separate library and can
//  load a newly built one without restarting Unity. It forwards Unity's audio effect callbacks and
//  the functions C# calls to the library loaded. On reload, it releases every effect instance in the
//  old library and creates it again in the new one, with the parameters it was given; C# then
//  rebuilds its graph.
//
//  Still loaded only at startup: this loader, the effects' definitions (their names and parameters),
//  and which functions C# can call.
//

#include <dlfcn.h>
#include <unistd.h>
#include <algorithm>
#include <cstdio>
#include <cstring>
#include <filesystem>
#include <map>
#include <memory>
#include <mutex>
#include <shared_mutex>
#include <string>
#include <vector>
#include "AudioPluginBRTUnity.h"
#include "Logging.h"

#ifndef BRT_HOT_RELOAD_CORE
#error "BRT_HOT_RELOAD_CORE must give the path of the plugin library to load"
#endif

namespace
{
    // Held shared by every forwarded call, exclusively while the library is swapped
    std::shared_mutex lock;

    void* library = nullptr;
    int loads = 0;
    BRT_LogCallback logCallback = nullptr;

    // The library's effects, and their definitions as given to Unity, with the callbacks below
    constexpr int maxEffects = 8;
    UnityAudioEffectDefinition* coreDefinitions[maxEffects] {};
    int coreEffectCount = 0;
    UnityAudioEffectDefinition definitions[maxEffects] {};
    UnityAudioEffectDefinition* definitionPointers[maxEffects] {};
    int effectCount = 0;
    std::vector<std::unique_ptr<UnityAudioParameterDefinition[]>> parameterDefinitions;
    std::vector<std::unique_ptr<std::string>> descriptions;

    // The spatializer's distance attenuation callback in the library, which Unity calls through ours
    UnityAudioEffect_DistanceAttenuationCallback coreDistanceAttenuation = nullptr;

    // Every effect instance, which of the effects it is, and the parameters it was given
    struct Instance { int effect; std::map<int, float> parameters; };
    std::map<UnityAudioEffectState*, Instance> instances;

    void log (int level, const std::string& message)
    {
        if (logCallback)
            logCallback (level, message.c_str());
        else
            fprintf (stderr, "%s\n", message.c_str());
    }

    // Each load is a fresh copy, so macOS doesn't give back the library it already has
    bool openLibrary()
    {
        namespace fs = std::filesystem;
        std::error_code error;
        const fs::path copy = fs::temp_directory_path (error) / ("BRTUnityCore-" + std::to_string (getpid()) + "-" + std::to_string (++loads) + ".dylib");
        fs::copy_file (BRT_HOT_RELOAD_CORE, copy, fs::copy_options::overwrite_existing, error);
        if (error)
        {
            log (2, "[BRT hot reload] Couldn't copy " + std::string (BRT_HOT_RELOAD_CORE) + ": " + error.message());
            return false;
        }
        library = dlopen (copy.c_str(), RTLD_NOW | RTLD_LOCAL);
        fs::remove (copy, error);
        if (! library)
        {
            log (2, std::string ("[BRT hot reload] Couldn't load the plugin library: ") + dlerror());
            return false;
        }

        using GetDefinitions = int (*) (UnityAudioEffectDefinition***);
        auto getDefinitions = (GetDefinitions) dlsym (library, "UnityGetAudioEffectDefinitions");
        UnityAudioEffectDefinition** found = nullptr;
        coreEffectCount = getDefinitions ? std::min (getDefinitions (&found), maxEffects) : 0;
        for (int i = 0; i < coreEffectCount; ++i)
            coreDefinitions[i] = found[i];

        if (logCallback)
            if (auto setLogCallback = (void (*) (BRT_LogCallback)) dlsym (library, "SetLogCallback"))
                setLogCallback (logCallback);
        return true;
    }

    void ensureLoaded()
    {
        if (! library)
            openLibrary();
    }

    // The library's definition of one of the effects given to Unity, found by name
    UnityAudioEffectDefinition* core (int effect)
    {
        for (int i = 0; i < coreEffectCount; ++i)
            if (std::strncmp (coreDefinitions[i]->name, definitions[effect].name, sizeof (definitions[effect].name)) == 0)
                return coreDefinitions[i];
        return nullptr;
    }

    void* symbol (const char* name)
    {
        return library ? dlsym (library, name) : nullptr;
    }

    //==========================================================================
    UNITY_AUDIODSP_RESULT UNITY_AUDIODSP_CALLBACK distanceAttenuation (UnityAudioEffectState* state, float distanceIn, float attenuationIn, float* attenuationOut)
    {
        std::shared_lock<std::shared_mutex> guard (lock);
        if (coreDistanceAttenuation)
            return coreDistanceAttenuation (state, distanceIn, attenuationIn, attenuationOut);
        *attenuationOut = attenuationIn;
        return UNITY_AUDIODSP_OK;
    }

    // Creates an instance in the library loaded, with Unity calling its distance attenuation through ours
    UNITY_AUDIODSP_RESULT createInCore (int effect, UnityAudioEffectState* state)
    {
        auto definition = core (effect);
        if (! definition || ! definition->create)
            return UNITY_AUDIODSP_OK;
        const auto result = definition->create (state);
        if (state->spatializerdata && state->spatializerdata->distanceattenuationcallback)
        {
            coreDistanceAttenuation = state->spatializerdata->distanceattenuationcallback;
            state->spatializerdata->distanceattenuationcallback = distanceAttenuation;
        }
        return result;
    }

    template <int Effect>
    struct Callbacks
    {
        static UNITY_AUDIODSP_RESULT UNITY_AUDIODSP_CALLBACK create (UnityAudioEffectState* state)
        {
            std::unique_lock<std::shared_mutex> guard (lock);
            ensureLoaded();
            instances[state] = { Effect, {} };
            return createInCore (Effect, state);
        }

        static UNITY_AUDIODSP_RESULT UNITY_AUDIODSP_CALLBACK release (UnityAudioEffectState* state)
        {
            std::unique_lock<std::shared_mutex> guard (lock);
            instances.erase (state);
            auto definition = core (Effect);
            return definition && definition->release ? definition->release (state) : UNITY_AUDIODSP_OK;
        }

        static UNITY_AUDIODSP_RESULT UNITY_AUDIODSP_CALLBACK reset (UnityAudioEffectState* state)
        {
            std::shared_lock<std::shared_mutex> guard (lock);
            auto definition = core (Effect);
            return definition && definition->reset ? definition->reset (state) : UNITY_AUDIODSP_OK;
        }

        static UNITY_AUDIODSP_RESULT UNITY_AUDIODSP_CALLBACK process (UnityAudioEffectState* state, float* in, float* out, unsigned int length, int inChannels, int outChannels)
        {
            std::shared_lock<std::shared_mutex> guard (lock);
            auto definition = core (Effect);
            if (definition && definition->process)
                return definition->process (state, in, out, length, inChannels, outChannels);
            if (in != out)
                std::memcpy (out, in, sizeof (float) * length * (size_t) outChannels);
            return UNITY_AUDIODSP_OK;
        }

        static UNITY_AUDIODSP_RESULT UNITY_AUDIODSP_CALLBACK setPosition (UnityAudioEffectState* state, unsigned int position)
        {
            std::shared_lock<std::shared_mutex> guard (lock);
            auto definition = core (Effect);
            return definition && definition->setposition ? definition->setposition (state, position) : UNITY_AUDIODSP_OK;
        }

        static UNITY_AUDIODSP_RESULT UNITY_AUDIODSP_CALLBACK setFloatParameter (UnityAudioEffectState* state, int index, float value)
        {
            std::unique_lock<std::shared_mutex> guard (lock);
            instances[state].parameters[index] = value;
            auto definition = core (Effect);
            return definition && definition->setfloatparameter ? definition->setfloatparameter (state, index, value) : UNITY_AUDIODSP_OK;
        }

        static UNITY_AUDIODSP_RESULT UNITY_AUDIODSP_CALLBACK getFloatParameter (UnityAudioEffectState* state, int index, float* value, char* valueString)
        {
            std::shared_lock<std::shared_mutex> guard (lock);
            auto definition = core (Effect);
            return definition && definition->getfloatparameter ? definition->getfloatparameter (state, index, value, valueString) : UNITY_AUDIODSP_OK;
        }

        static UNITY_AUDIODSP_RESULT UNITY_AUDIODSP_CALLBACK getFloatBuffer (UnityAudioEffectState* state, const char* name, float* buffer, int samples)
        {
            std::shared_lock<std::shared_mutex> guard (lock);
            auto definition = core (Effect);
            return definition && definition->getfloatbuffer ? definition->getfloatbuffer (state, name, buffer, samples) : UNITY_AUDIODSP_OK;
        }

        // A copy of the library's definition that calls the library through these, and owns its parameters
        static void define (const UnityAudioEffectDefinition& from)
        {
            auto& to = definitions[Effect];
            to = from;
            to.create = create;
            to.release = release;
            to.reset = reset;
            to.process = process;
            to.setposition = from.setposition ? setPosition : nullptr;
            to.setfloatparameter = setFloatParameter;
            to.getfloatparameter = getFloatParameter;
            to.getfloatbuffer = getFloatBuffer;

            auto parameters = std::make_unique<UnityAudioParameterDefinition[]> (from.numparameters);
            for (UInt32 i = 0; i < from.numparameters; ++i)
            {
                parameters[i] = from.paramdefs[i];
                descriptions.push_back (std::make_unique<std::string> (from.paramdefs[i].description ? from.paramdefs[i].description : ""));
                parameters[i].description = descriptions.back()->c_str();
            }
            to.paramdefs = parameters.get();
            parameterDefinitions.push_back (std::move (parameters));
        }
    };

    template <int Effect>
    void defineFrom (int index)
    {
        if constexpr (Effect < maxEffects)
        {
            if (Effect == index)
                Callbacks<Effect>::define (*coreDefinitions[index]);
            else
                defineFrom<Effect + 1> (index);
        }
    }
}

//==============================================================================
extern "C" UNITY_AUDIODSP_EXPORT_API int AUDIO_CALLING_CONVENTION UnityGetAudioEffectDefinitions (UnityAudioEffectDefinition*** definitionPointer)
{
    std::unique_lock<std::shared_mutex> guard (lock);
    if (effectCount == 0)
    {
        ensureLoaded();
        for (int i = 0; i < coreEffectCount; ++i)
            defineFrom<0> (i);
        effectCount = coreEffectCount;
        for (int i = 0; i < effectCount; ++i)
            definitionPointers[i] = &definitions[i];
    }
    *definitionPointer = definitionPointers;
    return effectCount;
}

/** Whether a newly built library was loaded: every effect instance is created again in it. */
extern "C" UNITY_AUDIODSP_EXPORT_API bool BRTHotReload()
{
    std::unique_lock<std::shared_mutex> guard (lock);

    for (auto& [state, instance] : instances)
        if (auto definition = core (instance.effect); definition && definition->release)
            definition->release (state);
    coreDistanceAttenuation = nullptr;
    if (library)
        dlclose (library);
    library = nullptr;
    coreEffectCount = 0;

    const bool loaded = openLibrary();
    for (auto& [state, instance] : instances)
    {
        createInCore (instance.effect, state);
        if (auto definition = core (instance.effect); definition && definition->setfloatparameter)
            for (auto [index, value] : instance.parameters)
                definition->setfloatparameter (state, index, value);
    }
    log (0, "[BRT hot reload] " + std::string (loaded ? "Loaded " : "Couldn't load ") + BRT_HOT_RELOAD_CORE +
         " (" + std::to_string (instances.size()) + " effect instances)");
    return loaded;
}

/** The library the loader loads, which a build replaces. */
extern "C" UNITY_AUDIODSP_EXPORT_API const char* BRTHotReloadLibraryPath()
{
    return BRT_HOT_RELOAD_CORE;
}

extern "C" UNITY_AUDIODSP_EXPORT_API void SetLogCallback (BRT_LogCallback callback)
{
    std::unique_lock<std::shared_mutex> guard (lock);
    logCallback = callback;
    ensureLoaded();
    if (auto set = (void (*) (BRT_LogCallback)) symbol ("SetLogCallback"))
        set (callback);
}

//==============================================================================
// The functions C# calls (AudioPluginBRTUnity.h), each calling the library's
#define BRT_FORWARD(Result, Name, Parameters, Arguments)                         \
    Result Name Parameters                                                       \
    {                                                                            \
        std::shared_lock<std::shared_mutex> guard (lock);                        \
        if (auto function = (Result (*) Parameters) symbol (#Name))              \
            return function Arguments;                                           \
        return Result();                                                         \
    }

BRT_FORWARD (void, BRTSpatializerResetIfNeeded, (int sampleRate, int dspBufferSize), (sampleRate, dspBufferSize))
BRT_FORWARD (void, BRTSpatializerDestroy, (), ())
BRT_FORWARD (bool, BRTCreateListener, (const char* listenerID), (listenerID))
BRT_FORWARD (bool, BRTRemoveListener, (const char* listenerID), (listenerID))
BRT_FORWARD (bool, BRTSetActiveListener, (const char* listenerID), (listenerID))
BRT_FORWARD (bool, BRTSetListenerGain, (const char* listenerID, float gain), (listenerID, gain))
BRT_FORWARD (bool, BRTSetListenerMatrix, (const char* listenerID, const float* worldToLocal), (listenerID, worldToLocal))
BRT_FORWARD (bool, BRTCreateListenerModel, (int type, const char* listenerModelId), (type, listenerModelId))
BRT_FORWARD (bool, BRTRemoveListenerModel, (const char* listenerModelId), (listenerModelId))
BRT_FORWARD (bool, BRTConnectListenerModel, (const char* listenerModelID, const char* listenerID), (listenerModelID, listenerID))
BRT_FORWARD (bool, BRTCreateEnvironmentModel, (int type, const char* environmentModelId), (type, environmentModelId))
BRT_FORWARD (bool, BRTRemoveEnvironmentModel, (const char* environmentModelId), (environmentModelId))
BRT_FORWARD (bool, BRTConnectEnvironmentModel, (const char* environmentModelId, const char* listenerModelId), (environmentModelId, listenerModelId))
BRT_FORWARD (void, BRTClearGraph, (), ())
BRT_FORWARD (void, BRTSetListenerModelParameters, (const char* listenerModelId, const BRTUnity::ListenerModelParameters* params), (listenerModelId, params))
BRT_FORWARD (void, BRTSetEnvironmentModelParameters, (const char* environmentModelId, const BRTUnity::EnvironmentModelParameters* params), (environmentModelId, params))
BRT_FORWARD (bool, BRTLoadHRTF, (const char* listenerModelID, const char* hrtfFile), (listenerModelID, hrtfFile))
BRT_FORWARD (bool, BRTLoadNearFieldCompensationFilter, (const char* listenerModelID, const char* nfcFile), (listenerModelID, nfcFile))
BRT_FORWARD (bool, BRTLoadBRIR, (const char* listenerModelID, const char* brirFile, const BRTUnity::BRIRWindow* window), (listenerModelID, brirFile, window))
BRT_FORWARD (void, BRTTrimResourceCache, (), ())
BRT_FORWARD (void, BRTGetSofaInfo, (const char* sofaFile, BRTUnity::SofaInfo* info), (sofaFile, info))
BRT_FORWARD (bool, BRTLoadSourceDirectivityTF, (const char* soundSourceID, const char* directivityFile), (soundSourceID, directivityFile))
BRT_FORWARD (void, BRTSetSourceDirectivityEnabled, (const char* soundSourceID, bool enabled), (soundSourceID, enabled))
BRT_FORWARD (bool, BRTCreateSoundSource, (const char* sourceId), (sourceId))
BRT_FORWARD (bool, BRTConnectSoundSource, (const char* soundSourceID, const char* listenerModelID), (soundSourceID, listenerModelID))
BRT_FORWARD (void, BRTReconnectAllSoundSources, (), ())
BRT_FORWARD (void, BRTSetSourceRouting, (const char* soundSourceID, const char* listenerID, const char* excludedModelIDs), (soundSourceID, listenerID, excludedModelIDs))
BRT_FORWARD (void, BRTRenderListenerOutput, (float* buffer, int length, int channels, int sampleRate, int caller), (buffer, length, channels, sampleRate, caller))
