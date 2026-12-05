#pragma once

#include <functional>
#include <map>
#include <memory>
#include <mutex>
#include <string>
#include "BRTLibrary.h"
#include "Logging.h"

namespace BRTUnity
{

/**
 * Data loaded from SOFA files (HRTFs, BRIRs, near-field compensation filters), kept so several
 * listener models can share one copy and a rebuilt graph doesn't read and resample the files
 * again. An entry is only valid for the sample rate and buffer size it was loaded at, which are
 * part of its key. Trim() drops the entries no model uses any more.
 */
class ResourceCache
{
public:
    using Data = std::shared_ptr<BRTServices::CServicesBase>;

    static ResourceCache& instance()
    {
        static ResourceCache cache;
        return cache;
    }

    /** Returns the cached data for the key, or loads it with load() and caches it. Null if loading fails. */
    Data get (const std::string& key, const std::function<Data()>& load)
    {
        const std::string fullKey = key + "|" + std::to_string (globalParameters.GetSampleRate())
                                        + "|" + std::to_string (globalParameters.GetBufferSize());
        {
            std::lock_guard<std::mutex> lock (mutex);
            if (auto it = entries.find (fullKey); it != entries.end())
            {
                BRT_Log (0, "Using cached " + key);
                return it->second;
            }
        }

        Data data = load();
        if (data == nullptr)
            return nullptr;

        std::lock_guard<std::mutex> lock (mutex);
        entries[fullKey] = data;
        return data;
    }

    /** Drops the entries that only the cache still holds. */
    void trim()
    {
        std::lock_guard<std::mutex> lock (mutex);
        for (auto it = entries.begin(); it != entries.end();)
            it = it->second.use_count() == 1 ? entries.erase (it) : std::next (it);
    }

    void clear()
    {
        std::lock_guard<std::mutex> lock (mutex);
        entries.clear();
    }

private:
    ResourceCache() = default;

    std::mutex mutex;
    std::map<std::string, Data> entries;
    Common::CGlobalParameters globalParameters;
};

} // namespace BRTUnity
