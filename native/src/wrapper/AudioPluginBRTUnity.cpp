
#include "AudioPluginBRTUnity.h"
#include "BRTLibraryWrapper.h"
#include "AppUtils.h"
#include "ResourceCache.h"
#include "Logging.h"

using namespace BRTUnity;

void BRTSpatializerResetIfNeeded (int sampleRate, int dspBufferSize)
{
    BRT_Log (0, "BRTSpatializerResetIfNeeded");
    BRTLibraryWrapper::initOrReplace (sampleRate, dspBufferSize);
}

void BRTRenderListenerOutput (float* buffer, int length, int channels, int sampleRate, int caller)
{
    // A BRT Manager rendered since the last block: it's in use, so leave the rendering to it.
    // Mixers are processed before the listener, so it has run for this block if it's running.
    static uint32_t managerBlocksSeen = 0;
    const auto managerBlocks = BRTLibraryWrapper::managerBlocks.load (std::memory_order_relaxed);
    if (managerBlocks != managerBlocksSeen)
    {
        managerBlocksSeen = managerBlocks;
        return;
    }

    // With two AudioListeners enabled, Unity runs both in each block; only the first renders.
    // Sources arrive before the listeners in each block, so a call with no new sources from
    // another AudioListener than the last to render is the same block. With no sources playing,
    // that can't be told from the next block, and the first block of the other one's tail is skipped.
    static uint32_t sourceBlocksSeen = 0;
    static int lastCaller = 0;
    const auto sourceBlocks = BRTLibraryWrapper::sourceBlocks.load (std::memory_order_relaxed);
    if (sourceBlocks == sourceBlocksSeen && caller != lastCaller)
        return;
    sourceBlocksSeen = sourceBlocks;
    lastCaller = caller;

    auto brt = BRTLibraryWrapper::instance();
    if (buffer == nullptr || channels != 2 || ! brt || ! brt->isCompatible (sampleRate, length))
        return;

    brt->process (buffer, buffer, (unsigned int) length, 2, 2);
}

bool BRTSetListenerGain (const char* listenerID, float gain)
{
    if (auto brtInstance = BRTLibraryWrapper::instance())
        return brtInstance->setListenerGain (listenerID, gain);
    return false;
}

bool BRTSetListenerMatrix (const char* listenerID, const float* worldToLocal)
{
    if (auto brtInstance = BRTLibraryWrapper::instance())
        return brtInstance->setListenerMatrix (listenerID, worldToLocal);
    return false;
}

void BRTSpatializerDestroy()
{
    BRT_Log (0, "BRTSpatializerDestroy");
    BRTLibraryWrapper::destroy();
}

bool BRTCreateListener (const char* listenerID)
{
    BRT_Log (0, "Creating Listener: " +  std::string (listenerID));
    
    if (auto brtInstance = BRTLibraryWrapper::instance())
        return brtInstance->createListener (listenerID);
    
    BRT_Log (2, "[BRTCreateListener]: No BRTLibrary instance found");
    return false;
}

bool BRTRemoveListener (const char* listenerID)
{
    BRT_Log (0, "Removing Listener: " +  std::string (listenerID));
    
    if (auto brtInstance = BRTLibraryWrapper::instance())
        return brtInstance->removeListener (listenerID);
    
    BRT_Log (2, "[BRTRemoveListener]: No BRTLibrary instance found");
    return false;
}

bool BRTSetActiveListener (const char* listenerID)
{
    BRT_Log (0, "Setting active listener: " + std::string (listenerID));
    
    if (auto brtInstance = BRTLibraryWrapper::instance())
        return brtInstance->setActiveListener (listenerID);
    
    BRT_Log (2, "[BRTSetActiveListener]: No BRTLibrary instance found");
    return false;
}

bool BRTCreateListenerModel (int type, const char* listenerModelId)
{
    BRT_Log (0, "Creating Listener Model: " +  std::string (listenerModelId) + " of type: " + std::to_string (type));
    
    auto brtInstance = BRTLibraryWrapper::instance();
    
    if (brtInstance == nullptr)
    {
        BRT_Log (2, "[BRTCreateListenerModel] No BRTLibrary instance found");
        return false;
    }
    
    using namespace BRTListenerModel;
    
    switch (type)
    {
        case 0:
            return brtInstance->createListenerModel<CListenerDirectHRTFConvolutionModel> (listenerModelId);
        case 1:
            return brtInstance->createListenerModel<CListenerAmbisonicVirtualLoudspeakersModel> (listenerModelId);
        case 2:
            return brtInstance->createListenerModel<CListenerDirectBRIRConvolutionModel> (listenerModelId);
        case 3:
            return brtInstance->createListenerModel<CListenerAmbisonicReverberantVirtualLoudspeakersModel> (listenerModelId);
        default:
            return brtInstance->createListenerModel<CListenerDirectHRTFConvolutionModel> (listenerModelId);
    }
}

bool BRTRemoveListenerModel (const char* listenerModelID)
{
    BRT_Log (0, "Removing Listener Model: " +  std::string (listenerModelID));
    
    if (auto brtInstance = BRTLibraryWrapper::instance())
        return brtInstance->removeListenerModel (listenerModelID);
    
    BRT_Log (2, "[BRTRemoveListenerModel] No BRTLibrary instance found");
    return false;
}

bool BRTConnectListenerModel (const char* listenerModelID, const char* listenerID)
{
    BRT_Log (0, "Connecting Listener Model: " +  std::string (listenerModelID) + " to listener: " + std::string (listenerID));
    
    if (auto brtInstance = BRTLibraryWrapper::instance())
        return brtInstance->connectListenerModel (listenerModelID, listenerID);
    
    BRT_Log (2, "[BRTConnectListenerModel] No BRTLibrary instance found");
    return false;
}

bool BRTCreateEnvironmentModel (int type, const char* environmentModelId)
{
    BRT_Log (0, "Creating Environment Model: " +  std::string (environmentModelId) + " of type: " + std::to_string (type));
    
    auto brtInstance = BRTLibraryWrapper::instance();
    
    if (brtInstance == nullptr)
    {
        BRT_Log (2, "[BRTCreateEnvironmentModel] No BRTLibrary instance found");
        return false;
    }
    
    using namespace BRTEnvironmentModel;
    
    switch (type)
    {
        case 0:
            return false;
        case 1:
            return brtInstance->createEnvironmentModel<CFreeFieldEnvironmentModel> (environmentModelId);
        case 2:
            return brtInstance->createEnvironmentModel<CSDNEnvironmentModel> (environmentModelId);
        case 3:
            return brtInstance->createEnvironmentModel<CISMEnvironmentModel> (environmentModelId);
        default:
            return brtInstance->createEnvironmentModel<CFreeFieldEnvironmentModel> (environmentModelId);
    }
}

bool BRTRemoveEnvironmentModel (const char* environmentModelId)
{
    BRT_Log (0, "Removing Environment Model: " +  std::string (environmentModelId));
    
    if (auto brtInstance = BRTLibraryWrapper::instance())
        return brtInstance->removeEnvironmentModel (environmentModelId);
    
    BRT_Log (2, "[BRTRemoveEnvironmentModel] No BRTLibrary instance found");
    return false;
}

bool BRTConnectEnvironmentModel (const char* environmentModelId, const char* listenerModelId)
{
    BRT_Log (0, "Connecting Environment Model: " +  std::string (environmentModelId) + " to listener model: " + std::string (listenerModelId));
    
    if (auto brtInstance = BRTLibraryWrapper::instance())
        return brtInstance->connectEnvironmentModel (environmentModelId, listenerModelId);
    
    BRT_Log (2, "[BRTConnectEnvironmentModel] No BRTLibrary instance found");
    return false;
}

void BRTClearGraph()
{
    BRT_Log (0, "BRTClearGraph");
    BRTLibraryWrapper::clearGraph();
}

void BRTSetListenerModelParameters (const char* listenerModelId, const BRTUnity::ListenerModelParameters* params)
{
    BRT_Log (0, "BRTSetListenerModelParameters");
    
    if (auto brtInstance = BRTLibraryWrapper::instance())
        return brtInstance->updateListenerModelParameters (listenerModelId, params);
    
    BRT_Log (2, "[BRTSetListenerModelParameters] No BRTLibrary instance found");
}

void BRTSetEnvironmentModelParameters (const char* environmentModelId, const BRTUnity::EnvironmentModelParameters* params)
{
    BRT_Log (0, "BRTSetEnvironmentModelParameters");
    
    if (auto brtInstance = BRTLibraryWrapper::instance())
        return brtInstance->updateEnvironmentModelParameters (environmentModelId, params);
    
    BRT_Log (2, "[BRTSetEnvironmentModelParameters] No BRTLibrary instance found");
}

bool BRTLoadHRTF (const char* listenerModelID, const char* hrtfFile)
{
    BRT_Log (0, std::string ("Loading HRTF ") + hrtfFile + " into " + listenerModelID);

    if (auto brtInstance = BRTLibraryWrapper::instance())
        return brtInstance->loadHRTF (listenerModelID, hrtfFile);

    BRT_Log (2, "[BRTLoadHRTF] No BRTLibrary instance found");
    return false;
}

bool BRTLoadNearFieldCompensationFilter (const char* listenerModelID, const char* nfcFile)
{
    BRT_Log (0, std::string ("Loading NFC filter ") + nfcFile + " into " + listenerModelID);

    if (auto brtInstance = BRTLibraryWrapper::instance())
        return brtInstance->loadNearFieldCompensationFilter (listenerModelID, nfcFile);

    BRT_Log (2, "[BRTLoadNearFieldCompensationFilter] No BRTLibrary instance found");
    return false;
}

bool BRTLoadBRIR (const char* listenerModelID, const char* brirFile, const BRTUnity::BRIRWindow* window)
{
    BRT_Log (0, std::string ("Loading BRIR ") + brirFile + " into " + listenerModelID);

    if (auto brtInstance = BRTLibraryWrapper::instance())
        return brtInstance->loadBRIR (listenerModelID, brirFile, window != nullptr ? *window : BRTUnity::BRIRWindow {});

    BRT_Log (2, "[BRTLoadBRIR] No BRTLibrary instance found");
    return false;
}

void BRTTrimResourceCache()
{
    BRTUnity::ResourceCache::instance().trim();
}

void BRTGetSofaInfo (const char* sofaFile, BRTUnity::SofaInfo* info)
{
    if (info != nullptr)
        *info = AppUtils::GetSofaInfo (sofaFile);
}

bool BRTLoadSourceDirectivityTF (const char* soundSourceID, const char* directivityFile)
{
    BRT_Log (0, "Loading DirectivityTF " +  std::string (directivityFile));
    
    if (auto brtInstance = BRTLibraryWrapper::instance())
        return brtInstance->setDirectivityTF (soundSourceID, directivityFile);
    
    BRT_Log (2, "[BRTLoadSourceDirectivityTF] No BRTLibrary instance found");
    return false;
}

void BRTSetSourceDirectivityEnabled (const char* soundSourceID, bool enabled)
{
    BRT_Log (0, "Setting Directivity enabled " +  std::string (enabled ? "true" : " false"));
    
    if (auto brtInstance = BRTLibraryWrapper::instance())
        return brtInstance->setDirectivityEnabled (soundSourceID, enabled);
    
    BRT_Log (2, "[BRTSetSourceDirectivityEnabled] No BRTLibrary instance found");
}

bool BRTCreateSoundSource (const char* sourceId)
{
    auto sourceIDStr = std::string (sourceId);
    BRT_Log (0, "Creating sound source: " + sourceIDStr);
    
    if (auto brtInstance = BRTLibraryWrapper::instance())
        return brtInstance->createSoundSource (sourceId);
    
    BRT_Log (2, "[BRTCreateSoundSource] No BRTLibrary instance found");
    return false;
}

bool BRTConnectSoundSource (const char* soundSourceID, const char* listenerModelID)
{
    BRT_Log (0, "Connecting sound source: " + std::string (soundSourceID));
    
    if (auto brt = BRTLibraryWrapper::instance())
        return brt->connectSoundSource (soundSourceID, listenerModelID);
    
    BRT_Log (2, "[BRTConnectSoundSource] No BRTLibrary instance found");
    return false;
}

void BRTReconnectAllSoundSources()
{
    BRT_Log (0, "Re-connecting sound sources");
    
    if (auto brtInstance = BRTLibraryWrapper::instance())
        return brtInstance->reconnectAllSoundSources();
    
    BRT_Log (2, "[BRTReconnectAllSoundSources] No BRTLibrary instance found");
}

void BRTSetSourceRouting (const char* soundSourceID, const char* listenerID, const char* excludedModelIDs)
{
    if (soundSourceID == nullptr)
        return;
    
    SourceRouting::Routing routing;
    routing.listenerID = listenerID != nullptr ? listenerID : "";
    
    std::string excluded = excludedModelIDs != nullptr ? excludedModelIDs : "";
    size_t start = 0;
    while (start <= excluded.size())
    {
        size_t end = excluded.find ('\n', start);
        if (end == std::string::npos)
            end = excluded.size();
        if (end > start)
            routing.excludedModels.insert (excluded.substr (start, end - start));
        start = end + 1;
    }
    
    BRT_Log (0, "Routing sound source " + std::string (soundSourceID) + " to listener '" + routing.listenerID +
                "', leaving out " + std::to_string (routing.excludedModels.size()) + " listener models");
    
    if (auto brtInstance = BRTLibraryWrapper::instance())
        brtInstance->setSourceRouting (soundSourceID, std::move (routing));
    else
        SourceRouting::instance().set (soundSourceID, std::move (routing));
}
