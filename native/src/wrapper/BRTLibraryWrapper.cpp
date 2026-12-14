
#include "BRTLibraryWrapper.h"
#include <type_traits>
#include "AppUtils.h"
#include "ResourceCache.h"

namespace BRTUnity
{

//==============================================================================
std::shared_ptr<BRTLibraryWrapper> BRTLibraryWrapper::brtInstance { nullptr };

std::shared_ptr<BRTLibraryWrapper> BRTLibraryWrapper::instance() noexcept
{
    return std::atomic_load_explicit (&brtInstance, std::memory_order_acquire);
}

//==============================================================================
BRTLibraryWrapper::ScopedSetup::ScopedSetup (BRTLibraryWrapper& w)
  : wrapper(w)
{
    wrapper.setupCounter.fetch_add (1, std::memory_order_release);
    wrapper.brtManager.BeginSetup();
}

BRTLibraryWrapper::ScopedSetup::~ScopedSetup()
{
    wrapper.brtManager.EndSetup();
    wrapper.setupCounter.fetch_sub (1, std::memory_order_release);
}

//==============================================================================
BRTLibraryWrapper::BRTLibraryWrapper (int sampleRate_, int bufferSize_)
  : sampleRate (sampleRate_), bufferSize (bufferSize_)
{
    globalParameters.SetSampleRate (sampleRate);
    globalParameters.SetBufferSize (bufferSize);

    // Attenuation by distance makes sources closer than 1 m louder without limit (SDN's direct
    // path, BRIR models): stop there, as SDN's reflections do
    globalParameters.SetMinimumAttenuationDistance (1.0f);

    outLeftBuffer.resize (bufferSize);
    outRightBuffer.resize (bufferSize);

    // Listener gains fade over 50 ms
    gainStep = 1.0f / (0.05f * (float) std::max (1, sampleRate));
    
    auto& errorHandler = Common::CErrorHandler::Instance();
    errorHandler.SetAssertMode (ASSERT_MODE_EMPTY);
    errorHandler.SetVerbosityMode (VERBOSITY_MODE_ALL);
}

BRTLibraryWrapper::~BRTLibraryWrapper()
{
}

//==============================================================================
void BRTLibraryWrapper::initOrReplace (int sampleRate, int bufferSize)
{
    auto current = std::atomic_load_explicit(&brtInstance, std::memory_order_acquire);

    if (current && current->isCompatible (sampleRate, bufferSize))
        return;

    BRT_Log (0, "[BRTLibraryWrapper] Creating new instance");
    auto newInstance = std::shared_ptr<BRTLibraryWrapper>
    (
        new BRTLibraryWrapper (sampleRate, bufferSize),
        [] (BRTLibraryWrapper* p)
        {
            delete p;
        }
    );
    std::atomic_store_explicit (&brtInstance, newInstance, std::memory_order_release);
}

//==============================================================================
void BRTLibraryWrapper::destroy()
{
    BRT_Log (0, "[BRTLibraryWrapper] Destroying old instance");
    std::atomic_store_explicit (&brtInstance, std::shared_ptr<BRTLibraryWrapper>{}, std::memory_order_release);
}

//==============================================================================
bool BRTLibraryWrapper::isCompatible (int newSampleRate, int newBufferSize) const noexcept
{
    return sampleRate == newSampleRate && bufferSize == newBufferSize;
}

bool BRTLibraryWrapper::isSuspended() const noexcept
{
    return setupCounter.load (std::memory_order_acquire) > 0;
}

//==============================================================================
void BRTLibraryWrapper::process (float* inBuffer, float* outBuffer,
                                 unsigned int length, int inCh, int outCh) noexcept
{
    if (isSuspended())
    {
        // Nothing to add while the graph is changed; the output passes through
        if (inBuffer != outBuffer)
            std::copy (inBuffer, inBuffer + length * outCh, outBuffer);
        return;
    }
    
    auto snapshot = SpatializerRegistry::instance().get();
    const float blockSeconds = (float) length / (float) sampleRate;

    // Sources that have gone don't keep their positions
    for (auto it = sourcePositions.begin(); it != sourcePositions.end();)
        it = snapshot->count (it->first) ? std::next (it) : sourcePositions.erase (it);

    Common::CTransform atAudioListener;
    bool audioListenerKnown;
    {
        std::lock_guard<std::mutex> lock (audioListenerLock);
        atAudioListener = audioListener;
        audioListenerKnown = hasAudioListener;
    }

    for (const auto& [id, s] : *snapshot)
    {
        const auto idString = std::to_string (id);

        Common::CTransform transform = s.sourceTransform;
        transform.SetPosition (sourcePositions[id].next (transform.GetPosition(), blockSeconds));

        if (auto source = brtManager.GetSoundSource (idString))
        {
            source->SetSourceTransform (transform);
            source->SetBuffer (s.buffer);
        }

        if (auto send = brtManager.GetSoundSource (sendID (idString)))
        {
            send->SetSourceTransform (transform);
            send->SetBuffer (s.sendBuffer.size() == s.buffer.size() ? s.sendBuffer : s.buffer);
        }
    }

    auto listeners = std::atomic_load_explicit (&allListeners, std::memory_order_acquire);

    // Each listener at the AudioListener or its own transform (the last one, if it's being changed),
    // its position moved steadily like the sources'
    for (auto& each : *listeners)
    {
        Common::CTransform transform = atAudioListener;
        bool known = audioListenerKnown;
        if (each->ownTransform.load (std::memory_order_acquire))
        {
            std::unique_lock<std::mutex> lock (each->matrixLock, std::try_to_lock);
            if (lock.owns_lock() && each->matrixChanged)
            {
                each->placed = ComputeListenerTransformFromMatrix (each->matrix, 1.0f);
                each->hasPlaced = true;
                each->matrixChanged = false;
            }
            if (each->hasPlaced)
            {
                transform = each->placed;
                known = true;
            }
        }
        if (! known)
            continue;   // where it is isn't known yet
        transform.SetPosition (each->position.next (transform.GetPosition(), blockSeconds));
        each->listener->SetListenerTransform (transform);
    }

    brtManager.ProcessAll();
    switchOffFadedModels();

    if (inBuffer != outBuffer)
        std::copy (inBuffer, inBuffer + length * 2, outBuffer);

    // Every listener's mix is taken, so none builds up, and added at its gain
    for (auto& each : *listeners)
    {
        each->listener->GetBuffers (outLeftBuffer, outRightBuffer);

        const float target = each->targetGain.load (std::memory_order_relaxed);
        float gain = each->gain;
        if (gain == 0.0f && target == 0.0f)
            continue;

        for (size_t i = 0; i < length && i < outLeftBuffer.size(); ++i)
        {
            if (gain != target)
                gain = gain < target ? std::min (target, gain + gainStep) : std::max (target, gain - gainStep);
            outBuffer[i * 2 + 0] += gain * outLeftBuffer[i];
            outBuffer[i * 2 + 1] += gain * outRightBuffer[i];
        }
        each->gain = gain;
    }
}

void BRTLibraryWrapper::switchOffFadedModels() noexcept
{
    std::unique_lock<std::mutex> lock (fadingOutLock, std::try_to_lock);
    if (! lock.owns_lock())
        return;   // the next block will

    for (auto it = fadingOut.begin(); it != fadingOut.end();)
    {
        if (--it->second > 0)
        {
            ++it;
            continue;
        }
        it->first->DisableModel();
        it = fadingOut.erase (it);
    }
}

//==============================================================================
bool BRTLibraryWrapper::createListener (const char* listenerID)
{
    const ScopedSetup guard (*this);
    
    if (brtManager.CreateListener<BRTBase::CListener> (listenerID))
    {
        // The first listener is heard until another is made active
        const bool first = std::atomic_load_explicit (&allListeners, std::memory_order_acquire)->empty();
        updateAllListeners();
        if (first)
            if (auto state = findListener (listenerID))
            {
                state->targetGain.store (1.0f);
                state->gain = 1.0f;
            }
        return true;
    }
    
    return false;
}

bool BRTLibraryWrapper::setActiveListener (const char* listenerID)
{
    if (! findListener (listenerID))
    {
        BRT_Log (2, "BRT: No listener " + std::string (listenerID) + " to make active");
        return false;
    }

    for (auto& each : *std::atomic_load_explicit (&allListeners, std::memory_order_acquire))
        each->targetGain.store (each->id == listenerID ? 1.0f : 0.0f, std::memory_order_relaxed);
    return true;
}

bool BRTLibraryWrapper::setListenerGain (const char* listenerID, float gain)
{
    if (auto state = findListener (listenerID))
    {
        state->targetGain.store (std::max (0.0f, gain), std::memory_order_relaxed);
        return true;
    }
    BRT_Log (2, "BRT: No listener " + std::string (listenerID) + " to set the gain of");
    return false;
}

bool BRTLibraryWrapper::setListenerMatrix (const char* listenerID, const float* worldToLocal)
{
    auto state = findListener (listenerID);
    if (! state)
        return false;

    if (worldToLocal == nullptr)
    {
        // Back at the AudioListener from the next source block
        state->ownTransform.store (false, std::memory_order_release);
        return true;
    }

    {
        std::lock_guard<std::mutex> lock (state->matrixLock);
        std::copy (worldToLocal, worldToLocal + 16, state->matrix);
        state->matrixChanged = true;
    }
    state->ownTransform.store (true, std::memory_order_release);
    return true;
}

std::shared_ptr<BRTLibraryWrapper::ListenerState> BRTLibraryWrapper::findListener (const char* listenerID) const
{
    if (listenerID == nullptr)
        return nullptr;
    for (auto& each : *std::atomic_load_explicit (&allListeners, std::memory_order_acquire))
        if (each->id == listenerID)
            return each;
    return nullptr;
}

void BRTLibraryWrapper::updateAllListeners()
{
    auto current = std::atomic_load_explicit (&allListeners, std::memory_order_acquire);
    auto next = std::make_shared<Listeners>();
    for (const auto& id : brtManager.GetListenerIDs())
    {
        auto listener = brtManager.GetListener (id);
        if (! listener)
            continue;

        auto existing = std::find_if (current->begin(), current->end(), [&] (auto& s) { return s->listener == listener; });
        if (existing != current->end())
        {
            next->push_back (*existing);
            continue;
        }
        auto state = std::make_shared<ListenerState>();
        state->id = id;
        state->listener = listener;
        next->push_back (state);
    }
    
    std::atomic_store_explicit (&allListeners, std::shared_ptr<const Listeners> (std::move (next)), std::memory_order_release);
}

bool BRTLibraryWrapper::removeListener (const char* listenerID)
{
    const ScopedSetup guard (*this);
    
    auto success = brtManager.RemoveListener (listenerID);
    updateAllListeners();
    return success;
}

bool BRTLibraryWrapper::removeListenerModel (const char* listenerModelID)
{
    const ScopedSetup guard (*this);
    directRooms.erase (listenerModelID);
    forgetConnections (listenerModelID);
    {
        std::lock_guard<std::mutex> lock (fadingOutLock);
        if (auto model = brtManager.GetListenerModel<BRTListenerModel::CListenerModelBase> (listenerModelID))
            fadingOut.erase (model);
    }
    return brtManager.RemoveListenerModel (listenerModelID);
}

bool BRTLibraryWrapper::connectListenerModel (const char* listenerModelID, const char* listenerID)
{
    const ScopedSetup guard (*this);
    
    if (auto listener = brtManager.GetListener (listenerID))
    {
        if (! listener->ConnectListenerModel (listenerModelID))
        {
            BRT_Log (2, "BRT: Error connecting listener model");
            return false;
        }
        
        BRT_Log (0,"Connected listener model " + std::string (listenerModelID));
        return true;
    }
    
    BRT_Log (2, "BRT: No listener found");
    return false;
}

bool BRTLibraryWrapper::removeEnvironmentModel (const char* environmentModelID)
{
    const ScopedSetup guard (*this);
    directRooms.erase (environmentModelID);
    activeRooms.erase (environmentModelID);
    forgetConnections (environmentModelID);
    return brtManager.RemoveEnvironmentModel (environmentModelID);
}

bool BRTLibraryWrapper::connectEnvironmentModel (const char* environmentModelID, const char* listenerModelID)
{
    const ScopedSetup guard (*this);
    
    if (auto listenerModel = brtManager.GetListenerModel<BRTListenerModel::CListenerModelBase> (listenerModelID))
    {
        if (! listenerModel->ConnectEnvironmentModel (environmentModelID))
        {
            BRT_Log (2, "BRT: Error connecting environment model");
            return false;
        }
        
        BRT_Log (0,"Connected environment model " + std::string (environmentModelID) + " to listener model " + std::string (listenerModelID));
        return true;
    }
    
    BRT_Log (2, "BRT: No listener model " + std::string (listenerModelID) + " found");
    return false;
}

void BRTLibraryWrapper::clearGraph()
{
    if (auto brt = instance())
    {
        auto localSampleRate = brt->sampleRate;
        auto localBufferSize = brt->bufferSize;
        
        destroy();
        initOrReplace (localSampleRate, localBufferSize);
    }
    
//    for (const auto& [id, s] : *snapshot)
//        if (auto source = brtManager.GetSoundSource (std::to_string (id)))
//            for (auto listenerModel : getListenerModels())
//                listenerModel->DisconnectSoundSource (std::to_string (id));
//    
//    for (auto environmentModelID : brtManager.GetEnvironmentModelIDs())
//        brtManager.RemoveEnvironmentModel (environmentModelID);
//    
//    for (auto listenerModelID : brtManager.GetListenerModelIDs())
//        brtManager.RemoveListenerModel (listenerModelID);
//    
//    for (auto listenerID : brtManager.GetListenerIDs())
//        brtManager.RemoveListener (listenerID);
}

bool BRTLibraryWrapper::createSoundSource (const char* soundSourceId, bool autoConnect)
{
    const ScopedSetup guard (*this);
    
    // The dry copy and the send (see sendID); either may exist already when reconnecting
    const std::string id (soundSourceId), send = sendID (id);
    bool created = brtManager.GetSoundSource (id) != nullptr
                || brtManager.CreateSoundSource<BRTSourceModel::CSourceDirectivityModel> (id) != nullptr;
    created = created && (brtManager.GetSoundSource (send) != nullptr
                || brtManager.CreateSoundSource<BRTSourceModel::CSourceDirectivityModel> (send) != nullptr);

    if (created && autoConnect)
        autoConnectSoundSource (id);

    return created;
}

bool BRTLibraryWrapper::removeSoundSource (const char* soundSourceId)
{
    const ScopedSetup guard (*this);
    
    bool removed = true;

    for (const auto& id : { std::string (soundSourceId), sendID (soundSourceId) })
    {
        for (const auto& listenerModel : getListenerModels())
            listenerModel->DisconnectSoundSource (id);

        for (const auto& environmentModel : getEnvironmentModels())
            environmentModel->DisconnectSoundSource (id);

        forgetConnections (id);
        removed = brtManager.RemoveSoundSource (id) && removed;
    }

    return removed;
}

bool BRTLibraryWrapper::connectSoundSource (std::string soundSourceID, std::string modelID)
{
    const ScopedSetup guard (*this);
    
    BRT_Log (0, "Connecting sound source " + soundSourceID + " to model " + modelID);
    
    bool connected = false;
    if (auto environmentModel = brtManager.GetEnvironmentModel<BRTEnvironmentModel::CEnviromentModelBase> (modelID))
        connected = environmentModel->ConnectSoundSource (soundSourceID);
    else if (auto listenerModel = brtManager.GetListenerModel<BRTListenerModel::CListenerModelBase> (modelID))
    {
        connected = listenerModel->ConnectSoundSource (soundSourceID);

        // BRT renders a source connected to a model that's off; switching it off again includes it
        if (connected && ! listenerModel->IsModelEnabled())
            listenerModel->DisableModel();
    }
    else
        BRT_Log (2, "Error connecting sound source " + soundSourceID + " to model " + modelID);

    if (connected)
        connections.insert ({ soundSourceID, modelID });
    return connected;
}

bool BRTLibraryWrapper::disconnectSoundSource (std::string soundSourceID, std::string modelID)
{
    const ScopedSetup guard (*this);
    connections.erase ({ soundSourceID, modelID });
    
    if (auto environmentModel = brtManager.GetEnvironmentModel<BRTEnvironmentModel::CEnviromentModelBase> (modelID))
        return environmentModel->DisconnectSoundSource (soundSourceID);
    
    if (auto listenerModel = brtManager.GetListenerModel<BRTListenerModel::CListenerModelBase> (modelID))
        return listenerModel->DisconnectSoundSource (soundSourceID);
    
    BRT_Log (2, "Error disconnecting sound source " + soundSourceID + " to model " + modelID);
    return false;
}

namespace
{
    std::string windowKey (const BRIRWindow& w)
    {
        return std::to_string (w.fadeInCentre) + "," + std::to_string (w.fadeInRamp) + ","
             + std::to_string (w.fadeOutCentre) + "," + std::to_string (w.fadeOutRamp);
    }
}

bool BRTLibraryWrapper::loadHRTF (const char* listenerModelID, const char* hrtfFile)
{
    auto hrtf = ResourceCache::instance().get (std::string ("HRTF|") + hrtfFile, [&]() -> ResourceCache::Data
    {
        auto table = std::make_shared<BRTServices::CSphericalInterpolatedFIRTable>();
        return AppUtils::LoadHRTFSofaFile (hrtfFile, table) ? table : nullptr;
    });

    if (hrtf == nullptr)
        return false;

    const ScopedSetup guard (*this);

    auto model = brtManager.GetListenerModel<BRTListenerModel::CListenerModelBase> (listenerModelID);
    if (model == nullptr || ! model->GetListenerModelCharacteristics().SupportHRTF())
    {
        BRT_Log (2, std::string ("Listener model ") + listenerModelID + " doesn't exist or doesn't use an HRTF");
        return false;
    }

    return model->SetHRTF (hrtf);
}

bool BRTLibraryWrapper::loadNearFieldCompensationFilter (const char* listenerModelID, const char* nfcFile)
{
    auto data = ResourceCache::instance().get (std::string ("NFC|") + nfcFile, [&]() -> ResourceCache::Data
    {
        auto table = std::make_shared<BRTServices::CSphericalSOSTable>();
        return AppUtils::LoadNearFieldSOSFilter (nfcFile, table) ? table : nullptr;
    });

    auto filters = std::dynamic_pointer_cast<BRTServices::CSphericalSOSTable> (data);
    if (filters == nullptr)
        return false;

    const ScopedSetup guard (*this);

    auto model = brtManager.GetListenerModel<BRTListenerModel::CListenerModelBase> (listenerModelID);
    if (model == nullptr || ! model->GetListenerModelCharacteristics().SupportNearFieldCompensation())
    {
        BRT_Log (2, std::string ("Listener model ") + listenerModelID + " doesn't exist or doesn't use near-field compensation");
        return false;
    }

    return model->SetNearFieldCompensationFilters (filters);
}

bool BRTLibraryWrapper::loadBRIR (const char* listenerModelID, const char* brirFile, const BRIRWindow& window)
{
    auto brir = ResourceCache::instance().get (std::string ("BRIR|") + brirFile + "|" + windowKey (window), [&]() -> ResourceCache::Data
    {
        auto table = std::make_shared<BRTServices::CSphericalFIRTable>();
        return AppUtils::LoadBRIRSofaFile (brirFile, table, window.fadeInCentre, window.fadeInRamp,
                                           window.fadeOutCentre, window.fadeOutRamp) ? table : nullptr;
    });

    if (brir == nullptr)
        return false;

    const ScopedSetup guard (*this);

    auto model = brtManager.GetListenerModel<BRTListenerModel::CListenerModelBase> (listenerModelID);
    if (model == nullptr || ! model->GetListenerModelCharacteristics().SupportBRIR())
    {
        BRT_Log (2, std::string ("Listener model ") + listenerModelID + " doesn't exist or doesn't use a BRIR");
        return false;
    }

    return model->SetHRBRIR (brir);
}

bool BRTLibraryWrapper::setDirectivityTF (std::string soundSourceID, const char* directivityFile)
{
    auto soundSource = brtManager.GetSoundSource (soundSourceID);
    
    if (! soundSource)
    {
        BRT_Log (2, "Error setting DirectivityTF. Sound Source " + std::string (soundSourceID) + " not found");
        return false;
    }
    
    auto directivityTF = std::make_shared<BRTServices::CSphericalInterpolatedFIRTable>();
    
    if (! AppUtils::LoadDirectivityTFSofaFile (directivityFile, directivityTF))
    {
        BRT_Log (2, "Error loading SOFA DirectivityTF");
        return false;
    }
    
    // The send radiates like the dry copy, so the rooms hear the same directivity
    const bool set = soundSource->SetDirectivity (directivityTF);
    if (auto send = brtManager.GetSoundSource (sendID (soundSourceID)))
        return send->SetDirectivity (directivityTF) && set;
    return set;
}

void BRTLibraryWrapper::setDirectivityEnabled (std::string soundSourceID, bool enabled)
{
    BRT_Log (0, "Setting DirectivityTF. Sound Source " + soundSourceID);
    
    if (auto soundSource = brtManager.GetSoundSource (soundSourceID))
    {
        soundSource->SetDirectivityEnable (enabled);

        if (auto send = brtManager.GetSoundSource (sendID (soundSourceID)))
            send->SetDirectivityEnable (enabled);
        
        int index = std::stoi (soundSourceID);
        
        auto snapshot = SpatializerRegistry::instance().get();
        SpatializerState state = snapshot.get()->at (index);
        state.enableDirectivity = enabled;
        SpatializerRegistry::instance().set (index, state);
        
        return;
    }
    
    BRT_Log (2, "Error setting DirectivityTF. Sound Source " + std::string (soundSourceID) + " not found");
}

auto setEnabled = [] (auto* obj, int8_t enabled, auto enableMethod, auto disableMethod) noexcept
{
    if (enabled > 0)
        (obj->*enableMethod)();
    else
        (obj->*disableMethod)();
};

// Forgets the audio a model holds. The ambisonic BRIR model's own reset frees and reallocates its
// convolvers, which for a long BRIR blocks the audio thread for tens of milliseconds; clearing
// them in place is quick.
template <typename Model>
void forgetAudio (Model& model)
{
    if constexpr (std::is_same_v<Model, BRTListenerModel::CListenerAmbisonicReverberantVirtualLoudspeakersModel>)
        model.ClearProcessorBuffers();
    else
        model.ResetProcessorBuffers();
}

// Switches a model on or off. One switched back on first forgets the audio it held when it was
// switched off, so a reverb tail from back then doesn't play.
template <typename... Resettable, typename Model>
void setModelEnabled (Model* model, int8_t enabled)
{
    if (enabled <= 0)
    {
        model->DisableModel();
        return;
    }
    if (! model->IsModelEnabled())
        (void) ((dynamic_cast<Resettable*> (model) ? (forgetAudio (*dynamic_cast<Resettable*> (model)), true) : false) || ...);
    model->EnableModel();
}

void BRTLibraryWrapper::applyListenerModelParameters (const char* modelId,
                                                      const ListenerModelParameters* p)
{
    std::string log =
            "applyListenerModelParameters model=" + std::string (modelId) +
            " | enabled=" + std::to_string (p->enabled) +
            " gain=" + std::to_string (p->gain) +
            " spatial=" + std::to_string (p->spatializationEnabled) +
            " interp=" + std::to_string (p->interpolationEnabled) +
            " itd=" + std::to_string (p->itdSimulationEnabled) +
            " near=" + std::to_string (p->nearFieldEffectEnabled) +
            " parallax=" + std::to_string (p->parallaxCorrectionEnabled) +
            " distance=" + std::to_string (p->distanceAttenuationEnabled);

    BRT_Log (0, log);
    
    for (auto listenerModel : getListenerModels())
    {
        if (listenerModel->GetModelID() == modelId)
        {
            using namespace BRTListenerModel;
            
            // One switched off fades out first: silent, then off after it's rendered (see fadingOut)
            {
                std::lock_guard<std::mutex> lock (fadingOutLock);
                if (p->enabled > 0 || ! listenerModel->IsModelEnabled())
                {
                    fadingOut.erase (listenerModel);
                    setModelEnabled<CListenerDirectHRTFConvolutionModel,
                                    CListenerDirectBRIRConvolutionModel,
                                    CListenerAmbisonicReverberantVirtualLoudspeakersModel> (listenerModel.get(), p->enabled);
                }
                else if (fadingOut.count (listenerModel) == 0)
                {
                    fadingOut[listenerModel] = 2;
                }
            }

            listenerModel->SetGain (p->enabled > 0 ? p->gain : 0.0f);
            
            setEnabled (listenerModel.get(), p->spatializationEnabled,
                        &CListenerModelBase::EnableSpatialization,
                        &CListenerModelBase::DisableSpatialization);

            setEnabled (listenerModel.get(), p->interpolationEnabled,
                        &CListenerModelBase::EnableInterpolation,
                        &CListenerModelBase::DisableInterpolation);

            setEnabled (listenerModel.get(), p->itdSimulationEnabled,
                        &CListenerModelBase::EnableITDSimulation,
                        &CListenerModelBase::DisableITDSimulation);

            setEnabled (listenerModel.get(), p->nearFieldEffectEnabled,
                        &CListenerModelBase::EnableNearFieldEffect,
                        &CListenerModelBase::DisableNearFieldEffect);

            setEnabled (listenerModel.get(), p->parallaxCorrectionEnabled,
                        &CListenerModelBase::EnableParallaxCorrection,
                        &CListenerModelBase::DisableParallaxCorrection);

            setEnabled (listenerModel.get(), p->distanceAttenuationEnabled,
                        &CListenerModelBase::EnableDistanceAttenuation,
                        &CListenerModelBase::DisableDistanceAttenuation);

            if (isRoom (*listenerModel))
            {
                // A BRIR can render the direct sound too, replacing its listener's dry copy
                setRouted (directRooms, modelId, p->enabled > 0 && p->rendersDirectSound > 0);
            }
        }
    }
}

std::set<std::string> BRTLibraryWrapper::listenersWithDirectRooms()
{
    std::set<std::string> listeners;

    for (const auto& id : directRooms)
    {
        auto listenerModelID = id;
        if (auto environment = brtManager.GetEnvironmentModel<BRTEnvironmentModel::CEnviromentModelBase> (id))
            listenerModelID = environment->GetIDEntryPoint ("listenerModelID")->GetData();

        if (auto model = brtManager.GetListenerModel<BRTListenerModel::CListenerModelBase> (listenerModelID))
            listeners.insert (model->GetListenerID());
    }

    return listeners;
}

void BRTLibraryWrapper::setRouted (std::set<std::string>& set, const std::string& id, bool in)
{
    if (in == (set.count (id) > 0))
        return;

    if (in)
        set.insert (id);
    else
        set.erase (id);

    reconnectAllSoundSources();
}

void BRTLibraryWrapper::applyEnvironmentModelParameters (const char* modelId,
                                                         const EnvironmentModelParameters* p)
{
    std::string log =
            "applyEnvironmentModelParameters model=" + std::string (modelId) +
            " | enabled=" + std::to_string (p->enabled) +
            " gain=" + std::to_string (p->gain) +
            " direct=" + std::to_string (p->directPathEnabled) +
            " reverb=" + std::to_string (p->reverbPathEnabled) +
            " delay=" + std::to_string (p->propagationDelayEnabled) +
            " distance=" + std::to_string (p->distanceAttenuationEnabled) +
            " distanceFactor=" + std::to_string (p->distanceAttenuationFactor) +
            " room=(" + std::to_string (p->roomLength) + "," +
                         std::to_string (p->roomWidth) + "," +
                         std::to_string (p->roomHeight) + ") centre=(" +
                         std::to_string (p->roomCentreX) + "," +
                         std::to_string (p->roomCentreY) + "," +
                         std::to_string (p->roomCentreZ) + ")";

    BRT_Log (0, log);
    
    for (auto environmentModel : getEnvironmentModels())
    {
        if (environmentModel->GetModelID() == modelId)
        {
            using namespace BRTEnvironmentModel;
            
            setModelEnabled<BRTEnvironmentModel::CSDNEnvironmentModel,
                            BRTEnvironmentModel::CISMEnvironmentModel,
                            BRTEnvironmentModel::CFreeFieldEnvironmentModel> (environmentModel.get(), p->enabled);
            
            environmentModel->SetGain (p->gain);

            // An SDN room can render the direct sound too, replacing its listener's dry copy
            const bool sdn = dynamic_cast<CSDNEnvironmentModel*> (environmentModel.get()) != nullptr;
            setRouted (directRooms, modelId, sdn && p->enabled > 0 && p->directPathEnabled > 0);
            {
                // A room switched on gets its sources as they play: its processors are told to bring them in
                // (ResetProcessorBuffers) before a block is rendered, rather than starting them with a step
                const ScopedSetup guard (*this);
                const bool active = p->enabled > 0 && ! isFreeField (*environmentModel);
                const bool switchedOn = active && activeRooms.count (modelId) == 0;
                setRouted (activeRooms, modelId, active);
                if (switchedOn)
                {
                    if (auto room = dynamic_cast<CSDNEnvironmentModel*> (environmentModel.get()))
                        room->ResetProcessorBuffers();
                    else if (auto room = dynamic_cast<CISMEnvironmentModel*> (environmentModel.get()))
                        room->ResetProcessorBuffers();
                }
            }
            
            setEnabled (environmentModel.get(), p->directPathEnabled,
                        &CEnviromentModelBase::EnableDirectPath,
                        &CEnviromentModelBase::DisableDirectPath);

            setEnabled (environmentModel.get(), p->reverbPathEnabled,
                        &CEnviromentModelBase::EnableReverbPath,
                        &CEnviromentModelBase::DisableReverbPath);

            setEnabled (environmentModel.get(), p->propagationDelayEnabled,
                        &CEnviromentModelBase::EnablePropagationDelay,
                        &CEnviromentModelBase::DisablePropagationDelay);
            
            setEnabled (environmentModel.get(), p->distanceAttenuationEnabled,
                        &CEnviromentModelBase::EnableDistanceAttenuation,
                        &CEnviromentModelBase::DisableDistanceAttenuation);
            
            environmentModel->SetDistanceAttenuationFactor (p->distanceAttenuationFactor);
            
            if (auto room = environmentModel->GetRoom())
            {
                BRT_Log (0, "Setting Room Dimenstions");
                room->SetupShoeBox (p->roomLength, p->roomWidth, p->roomHeight,
                                    Common::CVector3 (p->roomCentreX, p->roomCentreY, p->roomCentreZ));
                
                for (int wallIndex = 0; wallIndex < ENVIRONMENT_MODEL_SHOEBOX_WALL_COUNT; ++wallIndex)
                {
                    std::vector<double> absorptionBands; // BRT takes double precision since 3.0.10
                    absorptionBands.reserve (ENVIRONMENT_MODEL_WALL_ABSORPTION_BAND_COUNT);
                    
                    std::string wallLog = "  wall " + std::to_string (wallIndex) + " bands=";
                    
                    for (int coeffIndex = 0; coeffIndex < ENVIRONMENT_MODEL_WALL_ABSORPTION_BAND_COUNT; ++coeffIndex)
                    {
                        const int index = wallIndex * ENVIRONMENT_MODEL_WALL_ABSORPTION_BAND_COUNT + coeffIndex;
                        
                        float v = std::clamp (p->wallAbsorptionCoefficients[index], 0.0f, 1.0f);
                        absorptionBands.push_back (v);
                        
                        wallLog += std::to_string (v);
                        
                        if (coeffIndex < ENVIRONMENT_MODEL_WALL_ABSORPTION_BAND_COUNT - 1)
                            wallLog += ",";
                    }
                    
                    BRT_Log (0, wallLog);
                    
                    room->SetWallAbsortion (wallIndex, absorptionBands);
                }
                
                environmentModel->SetRoom (room);
            }
        }
    }
}

std::vector<std::shared_ptr<BRTListenerModel::CListenerModelBase>> BRTLibraryWrapper::getListenerModels()
{
    using ListenerModelBase = BRTListenerModel::CListenerModelBase;
    
    std::vector<std::shared_ptr<ListenerModelBase>> models;
    
    for (auto modelID : brtManager.GetListenerModelIDs())
        models.emplace_back (brtManager.GetListenerModel<ListenerModelBase> (modelID));
    
    return models;
}

std::vector<std::shared_ptr<BRTEnvironmentModel::CEnviromentModelBase>> BRTLibraryWrapper::getEnvironmentModels()
{
    using EnvironmentModelBase = BRTEnvironmentModel::CEnviromentModelBase;
    
    std::vector<std::shared_ptr<EnvironmentModelBase>> models;
    
    for (auto modelID : brtManager.GetEnvironmentModelIDs())
        models.emplace_back (brtManager.GetEnvironmentModel<EnvironmentModelBase> (modelID));
    
    return models;
}

} // namespace BRTUnity

