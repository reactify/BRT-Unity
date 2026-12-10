
#pragma once

#include <cstdint>

namespace BRTUnity
{

enum class ListenerModelType : int
{
    DirectHRTFConvolutionModel = 0,
    AmbisonicVirtualLoudspeakersModel = 1
};

#pragma pack(push, 1)
struct ListenerModelParameters
{
    ListenerModelType type;
    int8_t enabled;
    float gain;
    int8_t spatializationEnabled;
    int8_t interpolationEnabled;
    int8_t itdSimulationEnabled;
    int8_t nearFieldEffectEnabled;
    int8_t parallaxCorrectionEnabled;
    int8_t distanceAttenuationEnabled;
    int8_t propagationDelayEnabled;   // HRTF paths: delay the direct sound by distance (the built-in free field)
    int8_t rendersDirectSound;        // BRIR paths: the BRIR plays the direct sound, so the listener's HRTF paths don't
};
#pragma pack(pop)


/**
 * Fades applied to a BRIR when it's loaded, in seconds. Each fade is centred on its time and lasts
 * its ramp; 0 and 0 leave that end of the BRIR as it is. A fade-in after the direct sound removes
 * it, for configurations that render the direct sound with an HRTF.
 */
#pragma pack(push, 1)
struct BRIRWindow
{
    float fadeInCentre;
    float fadeInRamp;
    float fadeOutCentre;
    float fadeOutRamp;
};
#pragma pack(pop)


/** What a SOFA file contains, as reported by BRTGetSofaInfo. */
struct SofaInfo
{
    int sampleRate;    // Hz, or -1 if the file can't be read
    int measurements;  // M
    int receivers;     // R
    int emitters;      // E
    int samples;       // N, length of each impulse response
    int isFIR;         // 1 for impulse responses (HRTF, BRIR, directivity), 0 for other data such as SOS filters
    float levelDb;     // 10·log10(sampleRate × mean impulse response energy). The same filter recorded at
                       // different sample rates gives the same value, so files can be compared across rates.
};


enum class EnvironmentModelType : int
{
    NoEnvironment,
    FreeFieldEnvironment = 1,
    SDNEnvironment = 2,
    ISMEnvironment = 3,
};

constexpr int ENVIRONMENT_MODEL_SHOEBOX_WALL_COUNT = 6;
constexpr int ENVIRONMENT_MODEL_WALL_ABSORPTION_BAND_COUNT = 9;
constexpr int ENVIRONMENT_MODEL_WALL_ABSORPTION_COEFFICIENT_COUNT =
    ENVIRONMENT_MODEL_SHOEBOX_WALL_COUNT *
    ENVIRONMENT_MODEL_WALL_ABSORPTION_BAND_COUNT;

static_assert (ENVIRONMENT_MODEL_WALL_ABSORPTION_COEFFICIENT_COUNT == 54,
               "EnvironmentModelParameters expects 6 walls x 9 absorption coefficients.");

#pragma pack(push, 1)
struct EnvironmentModelParameters
{
    EnvironmentModelType type;
    int8_t enabled;
    float gain;
    int8_t directPathEnabled;
    int8_t reverbPathEnabled;
    int8_t propagationDelayEnabled;
    int8_t distanceAttenuationEnabled;
    float distanceAttenuationFactor;
    float roomLength;
    float roomWidth;
    float roomHeight;
    float roomCentreX;
    float roomCentreY;
    float roomCentreZ;

    float wallAbsorptionCoefficients[ENVIRONMENT_MODEL_WALL_ABSORPTION_COEFFICIENT_COUNT];
};
#pragma pack(pop)

} // namespace BRTUnity
