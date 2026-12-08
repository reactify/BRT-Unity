
#pragma once

#define NOMINMAX
#include <algorithm>
#include <atomic>
#include <cfloat>
#include <mutex>
#include <stack>
#include "BRTLibrary.h"
#include "Logging.h"
#include "Parameters.h"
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
            if (! brtManager.GetSoundSource (idString))
                createSoundSource (idString.c_str(), false);
            
            autoConnectSoundSource (idString);
        };
    }
    
    void autoConnectSoundSource (std::string soundSourceID)
    {
        BRT_Log (0, "Attempt to reconnect sound source: " + soundSourceID);
        
        const auto routing = SourceRouting::instance().get (soundSourceID);
        
        // A listener model with environment models gets the source through each of them (each
        // renders its own paths, e.g. ISM early reflections and SDN); one without gets it directly.
        // Models the source's routing leaves out don't get it at all.
        for (auto listenerModel : getListenerModels())
        {
            auto listenerModelID = listenerModel->GetModelID();
            const bool feeds = routing.feeds (listenerModelID);
            
            bool hasEnvironments = false;
            
            for (auto environmentModel : getEnvironmentModels())
            {
                auto environmentModelID = environmentModel->GetModelID();
                
                if (environmentModel->GetIDEntryPoint("listenerModelID")->GetData() == listenerModelID)
                {
                    disconnectSoundSource (soundSourceID, environmentModelID);
                    if (feeds)
                        connectSoundSource (soundSourceID, environmentModelID);
                    
                    hasEnvironments = true;
                }
            }
            
            disconnectSoundSource (soundSourceID, listenerModelID);
            if (feeds && ! hasEnvironments)
                connectSoundSource (soundSourceID, listenerModelID);
        }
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
    
    /** Moves the listeners that are at Unity's AudioListener (all but those given a matrix). Audio thread. */
    void setListenerTransform (Common::CTransform newTransform)
    {
        if (auto all = std::atomic_load_explicit (&allListeners, std::memory_order_acquire))
            for (auto& each : *all)
                if (! each->ownTransform.load (std::memory_order_acquire))
                    each->listener->SetListenerTransform (newTransform);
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
    };

    // Every listener, for the audio thread. Replaced, never modified; states carry over.
    using Listeners = std::vector<std::shared_ptr<ListenerState>>;
    std::shared_ptr<const Listeners> allListeners = std::make_shared<const Listeners>();
    void updateAllListeners();
    std::shared_ptr<ListenerState> findListener (const char* listenerID) const;
    Common::CGlobalParameters globalParameters;
    
    int sampleRate, bufferSize;
    float gainStep;   // the most a listener's gain changes per sample
    CMonoBuffer<float> outLeftBuffer;
    CMonoBuffer<float> outRightBuffer;
};


//==============================================================================
template <typename ListenerModelType>
inline bool BRTLibraryWrapper::createListenerModel (const char* listenerModelId)
{
    const ScopedSetup guard (*this);
    
    if (auto model = brtManager.CreateListenerModel<ListenerModelType> (listenerModelId))
        return true;
        
    return false;
}

//==============================================================================
template <typename EnvironmentModelType>
inline bool BRTLibraryWrapper::createEnvironmentModel (const char* environmentModelId)
{
    const ScopedSetup guard (*this);
    
    if (auto model = brtManager.CreateEnvironment<EnvironmentModelType> (environmentModelId))
        return true;
        
    return false;
}

} // namespace BRTUnity
