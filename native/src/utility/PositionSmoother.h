#pragma once

#include <algorithm>
#include <cmath>
#include "BRTLibrary.h"

/**
 * Moves a position smoothly after the one Unity gives. Unity moves objects once per frame, and a
 * frame spans a few audio blocks: followed directly, a moving source would stand still for some
 * blocks and jump in the next, and so would its propagation delay, making its Doppler warble. This
 * follows it like a critically damped spring, with a time constant of about a frame, so it moves at
 * a steady speed about two frames behind and settles without overshooting. A jump faster than sound
 * is taken at once. Audio thread.
 */
class PositionSmoother
{
public:
    /** The position for this block, given the latest one Unity gave and how long a block is. */
    Common::CVector3 next (const Common::CVector3& target, float blockSeconds)
    {
        ++blocksSinceChange;

        if (! started)
        {
            started = true;
            latest = target;
            return current = target;
        }

        if (target.x != latest.x || target.y != latest.y || target.z != latest.z)
        {
            // The frame's length in blocks, averaged; a longer wait is a pause, not a frame
            const float blocks = (float) blocksSinceChange;
            if (frameBlocks <= 0.0f)
                frameBlocks = std::min (blocks, maxFrameSeconds / blockSeconds);
            else if (blocks < 2.5f * frameBlocks)
                frameBlocks = std::min (frameBlocks + 0.2f * (blocks - frameBlocks), maxFrameSeconds / blockSeconds);
            blocksSinceChange = 0;

            const float jump = (target - latest).GetDistance();
            latest = target;
            if (jump > speedOfSound * std::max (frameBlocks, 1.0f) * blockSeconds)
            {
                velocity = Common::CVector3();
                return current = target;
            }
        }

        if (frameBlocks <= 1.0f)
        {
            // Unity gives a position every block
            velocity = Common::CVector3();
            return current = latest;
        }

        // One block of a critically damped spring towards the latest position (exact, for a still target)
        const float omega = 1.0f / frameBlocks;
        const float decay = std::exp (-omega);
        const Common::CVector3 offset = current - latest;
        const Common::CVector3 push = velocity + offset * omega;
        current = latest + (offset + push) * decay;
        velocity = (velocity - push * omega) * decay;
        return current;
    }

private:
    static constexpr float speedOfSound = 343.0f;
    static constexpr float maxFrameSeconds = 0.1f;

    bool started = false;
    Common::CVector3 current, latest, velocity;   // velocity: per block
    int blocksSinceChange = 0;
    float frameBlocks = 0.0f;
};
