#pragma once

#include <mutex>
#include <set>
#include <string>
#include <unordered_map>

/**
 * Which listener models each sound source feeds. By default a source feeds every listener model
 * (directly, or through the environment models connected to it). A routing can restrict it to one
 * listener's models and leave out some of them.
 *
 * Kept outside the BRT instance, so routings survive the graph being rebuilt. Listener model IDs
 * are "listener/path" (see BRTSystem.ModelID), so a model's listener is the part before the '/'.
 */
class SourceRouting
{
public:
    struct Routing
    {
        std::string listenerID;               // empty for every listener
        std::set<std::string> excludedModels; // listener model IDs

        bool feeds (const std::string& listenerModelID) const
        {
            if (! listenerID.empty() && listenerModelID.substr (0, listenerModelID.find ('/')) != listenerID)
                return false;

            return excludedModels.count (listenerModelID) == 0;
        }
    };

    static SourceRouting& instance()
    {
        static SourceRouting r;
        return r;
    }

    Routing get (const std::string& sourceID) const
    {
        std::lock_guard<std::mutex> lock (mutex);
        auto it = routings.find (sourceID);
        return it != routings.end() ? it->second : Routing {};
    }

    void set (const std::string& sourceID, Routing routing)
    {
        std::lock_guard<std::mutex> lock (mutex);
        routings[sourceID] = std::move (routing);
    }

    void erase (const std::string& sourceID)
    {
        std::lock_guard<std::mutex> lock (mutex);
        routings.erase (sourceID);
    }

private:
    mutable std::mutex mutex;
    std::unordered_map<std::string, Routing> routings;
};
