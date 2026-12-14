
#pragma once

#define NOMINMAX
#include <algorithm>
#include <atomic>
#include <cfloat>
#include <map>
#include <mutex>
#include <set>
#include <stack>
#include <unordered_map>
#include "BRTLibrary.h"
#include "Logging.h"
#include "Parameters.h"
#include "PositionSmoother.h"
#include "SpatializerRegistry.h"
#include "SourceRouting.h"
#include "IdPool.h"

namespace BRTUnity
{

class GlobalIdPool {
public:
    static IdPool& instance() {
        static IdPool pool;   // thread-safe in C++11+
        return pool;
    }

private:
    GlobalIdPool() = default;
};

//==============================================================================
class BRTLibraryWrapper
{
    class ScopedSetup
    {
    public:
        explicit ScopedSetup (BRTLibraryWrapper& w);
        ~ScopedSetup();
    private:
        BRTLibraryWrapper& wrapper;
    };
    
public:
    // Audio-thread safe accessor
    static std::shared_ptr<BRTLibraryWrapper> instance() noexcept;

    // Main-thread init/replacement
    static void initOrReplace (int sampleRate, int bufferSize);
    static void destroy();

    bool isCompatible (int sampleRate, int bufferSize) const noexcept;

    void process (float* in, float* out, unsigned int len, int inCh, int outCh) noexcept;

    // Blocks rendered by a BRT Manager mixer effect. While it renders, the AudioListener
    // output (BRTRenderListenerOutput) leaves the rendering to it.
    inline static std::atomic<uint32_t> managerBlocks { 0 };

    // Blocks of sound sources received by the spatializer effects, which run before the
    // AudioListener in each block (see BRTRenderListenerOutput).
    inline static std::atomic<uint32_t> sourceBlocks { 0 };
    
    //==========================================================================
    bool createListener (const char* listenerID);
    bool removeListener (const char* listenerID);
    /** Makes a listener the only one heard, fading the others out (see setListenerGain). */
    bool setActiveListener (const char* listenerID);
    /** How loud a listener is in the output, from 0 (not heard); changes fade over a short ramp. */
    bool setListenerGain (const char* listenerID, float gain);
    /**
     * Puts a listener where a Unity transform is, given its worldToLocalMatrix (column-major, as
     * the spatializer's listener matrix), or back at the AudioListener if the matrix is null.
     */
    bool setListenerMatrix (const char* listenerID, const float* worldToLocal);
    
    template <typename ListenerModelType>
    bool createListenerModel (const char* listenerModelID);
    bool removeListenerModel (const char* listenerModelID);
    bool connectListenerModel (const char* listenerModelID, const char* listenerID);
    
    template <typename EnvironmentModelType>
    bool createEnvironmentModel (const char* environmentModelID);
    bool removeEnvironmentModel (const char* environmentModelID);
    bool connectEnvironmentModel (const char* environmentModelID, const char* listenerModelID);
    
    static void clearGraph();
    
    //==========================================================================
    bool createSoundSource (const char* soundSourceID, bool autoConnect = true);
    bool removeSoundSource (const char* soundSourceID);
    bool connectSoundSource (std::string soundSourceID, std::string listenerModelID);
    bool disconnectSoundSource (std::string soundSourceID, std::string listenerModelID);
    void reconnectAllSoundSources()
    {
        auto snapshot = SpatializerRegistry::instance().get();
        
        for (const auto& [id, state] : *snapshot)
        {
            auto idString = std::to_string (id);
                
            // A new source starts without directivity; SpatializerSource sets it again after a
            // rebuild. An existing one keeps its own setting.
            if (! brtManager.GetSoundSource (idString) || ! brtManager.GetSoundSource (sendID (idString)))
                createSoundSource (idString.c_str(), false);
            
            autoConnectSoundSource (idString);
        };
    }
    
    /**
     * The BRT source carrying a Unity source's send: its sound at the AudioSource's Reverb Zone Mix,
     * which feeds the rooms. The Unity source's own BRT source is its dry copy, which feeds the
     * direct sound. BRT has no per-source level, so the send has to be a source of its own.
     */
    static std::string sendID (const std::string& soundSourceID) { return soundSourceID + "/send"; }

    /**
     * Connects a source's two copies by its routing (see SourceRouting), changing only connections
     * that differ: a source connected again starts from silence, which clicks.
     *
     * The dry copy is the direct sound. It feeds each HRTF listener model directly, with no
     * propagation delay: Unity gives sources their Doppler. A listener with a room that renders the
     * direct sound itself (see directRooms) gets no dry copy at all.
     *
     * The send feeds the rooms: SDN and ISM environments that are on (see activeRooms), and BRIR
     * listener models. Free-field environments added by configurations aren't fed; the built-in
     * one replaces them.
     */
    void autoConnectSoundSource (std::string soundSourceID)
    {
        BRT_Log (0, "Attempt to reconnect sound source: " + soundSourceID);

        const auto routing = SourceRouting::instance().get (soundSourceID);
        const auto send = sendID (soundSourceID);
        const auto directListeners = listenersWithDirectRooms();

        for (auto listenerModel : getListenerModels())
        {
            auto listenerModelID = listenerModel->GetModelID();
            const bool feeds = routing.feeds (listenerModelID);
            const bool room = isRoom (*listenerModel);
            const bool dry = feeds && ! room && directListeners.count (listenerModel->GetListenerID()) == 0;

            for (auto environmentModel : getEnvironmentModels())
            {
                if (environmentModel->GetIDEntryPoint("listenerModelID")->GetData() != listenerModelID)
                    continue;

                auto environmentModelID = environmentModel->GetModelID();
                setConnected (soundSourceID, environmentModelID, false);
                setConnected (send, environmentModelID, feeds && activeRooms.count (environmentModelID) > 0);
            }

            setConnected (soundSourceID, listenerModelID, dry);
            setConnected (send, listenerModelID, feeds && room);
        }
    }

    /** Connects a source to a model or disconnects it, if it isn't already. */
    void setConnected (const std::string& soundSourceID, const std::string& modelID, bool connected)
    {
        if ((connections.count ({ soundSourceID, modelID }) > 0) == connected)
            return;
        if (connected)
            connectSoundSource (soundSourceID, modelID);
        else
            disconnectSoundSource (soundSourceID, modelID);
    }
    
    /** Sets which listener models a source feeds (see SourceRouting) and reconnects it. */
    void setSourceRouting (std::string soundSourceID, SourceRouting::Routing routing)
    {
        SourceRouting::instance().set (soundSourceID, std::move (routing));
        
        if (brtManager.GetSoundSource (soundSourceID))
            autoConnectSoundSource (soundSourceID);
    }
    
    //==========================================================================
    /** Load a file into one listener model, sharing data already loaded by others (see ResourceCache). */
    bool loadHRTF (const char* listenerModelID, const char* hrtfFile);
    bool loadNearFieldCompensationFilter (const char* listenerModelID, const char* nfcFile);
    bool loadBRIR (const char* listenerModelID, const char* brirFile, const BRIRWindow& window);
    bool setDirectivityTF (std::string soundSourceID, const char* directivityFile);
    void setDirectivityEnabled (std::string soundSourceID, bool enabled);

    //==========================================================================
    void updateListenerModelParameters (const char* modelId, const ListenerModelParameters* p)
    {
        applyListenerModelParameters (modelId, p);
    }
    
    void updateEnvironmentModelParameters (const char* modelId, const EnvironmentModelParameters* p)
    {
        applyEnvironmentModelParameters (modelId, p);
    }
    
    /** Where Unity's AudioListener is, for the listeners there (all but those given a matrix). Audio thread. */
    void setListenerTransform (Common::CTransform newTransform)
    {
        std::lock_guard<std::mutex> lock (audioListenerLock);
        audioListener = newTransform;
        hasAudioListener = true;
    }
    
protected:
    std::atomic<uint32_t> setupCounter { 0 };
    
private:
    //==========================================================================
    BRTLibraryWrapper (int sampleRate, int bufferSize);
    ~BRTLibraryWrapper();
    
    bool isSuspended() const noexcept;
    void applyListenerModelParameters (const char* modelId, const ListenerModelParameters* p);
    void applyEnvironmentModelParameters (const char* modelId, const EnvironmentModelParameters* p);
    std::vector<std::shared_ptr<BRTListenerModel::CListenerModelBase>> getListenerModels();
    std::vector<std::shared_ptr<BRTEnvironmentModel::CEnviromentModelBase>> getEnvironmentModels();

    /** Whether a listener model renders a room (a BRIR), so it's fed by sends. */
    static bool isRoom (BRTListenerModel::CListenerModelBase& model)
    {
        return model.GetListenerModelCharacteristics().SupportBRIR();
    }

    static bool isFreeField (BRTEnvironmentModel::CEnviromentModelBase& model)
    {
        return dynamic_cast<BRTEnvironmentModel::CFreeFieldEnvironmentModel*> (&model) != nullptr;
    }

    /**
     * Rooms that render the direct sound themselves, while they're on: BRIR listener models and
     * SDN environments, by ID. Their listeners get no dry copy.
     */
    std::set<std::string> directRooms;

    /**
     * SDN and ISM environments that are on, by ID: only these get sends. An SDN environment that's
     * off passes its input straight through as direct sound, which would play the send unattenuated.
     */
    std::set<std::string> activeRooms;

    /** Each source and the model it's connected to, by ID, as connectSoundSource made them. */
    std::set<std::pair<std::string, std::string>> connections;

    /** Forgets the connections of a source or model that's removed. */
    void forgetConnections (const std::string& id)
    {
        for (auto it = connections.begin(); it != connections.end();)
            it = it->first == id || it->second == id ? connections.erase (it) : std::next (it);
    }

    /** The listeners of directRooms. */
    std::set<std::string> listenersWithDirectRooms();

    /** Adds or removes an ID, and reconnects every source if that changed how they're routed. */
    void setRouted (std::set<std::string>& set, const std::string& id, bool in);

    // Shared instance
    static std::shared_ptr<BRTLibraryWrapper> brtInstance;
    
    BRTBase::CBRTManager brtManager;

    // A listener as the audio thread sees it: how loud it is and where it is.
    struct ListenerState
    {
        std::string id;
        std::shared_ptr<BRTBase::CListener> listener;
        std::atomic<float> targetGain { 0.0f };
        float gain = 0.0f;                          // audio thread: ramps towards targetGain
        std::atomic<bool> ownTransform { false };   // false: at the AudioListener
        std::mutex matrixLock;                      // guards matrix and matrixChanged
        float matrix[16] {};
        bool matrixChanged = false;
        Common::CTransform placed;                  // audio thread: from matrix
        bool hasPlaced = false;
        PositionSmoother position;                  // audio thread
    };

    // Where Unity's AudioListener is, from the sources' blocks
    std::mutex audioListenerLock;
    Common::CTransform audioListener;
    bool hasAudioListener = false;

    // Each source's position, moved steadily between Unity's frames. Audio thread.
    std::unordered_map<int, PositionSmoother> sourcePositions;

    // Every listener, for the audio thread. Replaced, never modified; states carry over.
    using Listeners = std::vector<std::shared_ptr<ListenerState>>;
    std::shared_ptr<const Listeners> allListeners = std::make_shared<const Listeners>();
    void updateAllListeners();
    std::shared_ptr<ListenerState> findListener (const char* listenerID) const;
    Common::CGlobalParameters globalParameters;
    
    int sampleRate, bufferSize;
    float gainStep;   // the most a listener's gain changes per sample

    /**
     * Listener models being switched off, and how many more blocks they render first: BRT stops a
     * model at once, which clicks, so its gain fades out (see CListenerModelBase) before it stops.
     * The audio thread switches them off; one switched on again meanwhile is left on.
     */
    std::map<std::shared_ptr<BRTListenerModel::CListenerModelBase>, int> fadingOut;
    std::mutex fadingOutLock;
    void switchOffFadedModels() noexcept;
    CMonoBuffer<float> outLeftBuffer;
    CMonoBuffer<float> outRightBuffer;
};


//==============================================================================
template <typename ListenerModelType>
inline bool BRTLibraryWrapper::createListenerModel (const char* listenerModelId)
{
    const ScopedSetup guard (*this);
    
    return brtManager.CreateListenerModel<ListenerModelType> (listenerModelId) != nullptr;
}

//==============================================================================
template <typename EnvironmentModelType>
inline bool BRTLibraryWrapper::createEnvironmentModel (const char* environmentModelId)
{
    const ScopedSetup guard (*this);
    
    // Unity gives sources their Doppler, so the direct sound has no propagation delay, and the rest
    // is delayed by as much as it's longer
    if (auto model = brtManager.CreateEnvironment<EnvironmentModelType> (environmentModelId))
    {
        model->EnableRelativePropagationDelay();
        return true;
    }

    return false;
}

} // namespace BRTUnity
