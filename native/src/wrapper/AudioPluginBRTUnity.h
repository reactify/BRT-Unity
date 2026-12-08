
#pragma once

#include "AudioPluginInterface.h"
#include "Parameters.h"

#ifdef __cplusplus
extern "C" {
#endif

UNITY_AUDIODSP_EXPORT_API
void BRTSpatializerResetIfNeeded (int sampleRate, int dspBufferSize);

UNITY_AUDIODSP_EXPORT_API
void BRTSpatializerDestroy();

UNITY_AUDIODSP_EXPORT_API
bool BRTCreateListener (const char* listenerID);

// Removing listeners and models
//
// BRT doesn't detach audio connections when an object is removed, so removing one that still has
// something connected can crash on the next audio block. Remove in this order:
//   1. sound sources (releasing a spatialized AudioSource removes its source)
//   2. environment models
//   3. listener models
//   4. the listener
// A listener model removed while connected to its listener stays connected until the listener is
// removed. BRTClearGraph is always safe, as it recreates the BRT instance.

UNITY_AUDIODSP_EXPORT_API
bool BRTRemoveListener (const char* listenerID);
/** Makes a listener the only one heard, fading from the others, without rebuilding the graph. */
UNITY_AUDIODSP_EXPORT_API
bool BRTSetActiveListener (const char* listenerID);

/** Sets how loud a listener is in the output (0 for not heard), fading to it. */
UNITY_AUDIODSP_EXPORT_API
bool BRTSetListenerGain (const char* listenerID, float gain);

/**
 * Puts a listener where a Unity transform is, given its worldToLocalMatrix (16 floats,
 * column-major), or back at the AudioListener if worldToLocal is null.
 */
UNITY_AUDIODSP_EXPORT_API
bool BRTSetListenerMatrix (const char* listenerID, const float* worldToLocal);

UNITY_AUDIODSP_EXPORT_API
bool BRTCreateListenerModel (int type, const char* listenerModelId);

UNITY_AUDIODSP_EXPORT_API
bool BRTRemoveListenerModel (const char* listenerModelId);

UNITY_AUDIODSP_EXPORT_API
bool BRTConnectListenerModel (const char* listenerModelID, const char* listenerID);

UNITY_AUDIODSP_EXPORT_API
bool BRTCreateEnvironmentModel (int type, const char* environmentModelId);

UNITY_AUDIODSP_EXPORT_API
bool BRTRemoveEnvironmentModel (const char* environmentModelId);

UNITY_AUDIODSP_EXPORT_API
bool BRTConnectEnvironmentModel (const char* environmentModelId, const char* listenerModelId);

UNITY_AUDIODSP_EXPORT_API
void BRTClearGraph();

UNITY_AUDIODSP_EXPORT_API
void BRTSetListenerModelParameters (const char* listenerModelId, const BRTUnity::ListenerModelParameters* params);

UNITY_AUDIODSP_EXPORT_API
void BRTSetEnvironmentModelParameters (const char* environmentModelId, const BRTUnity::EnvironmentModelParameters* params);

// Loading files into listener models
//
// Each file is loaded into the listener model given by ID; models that use the same file at the
// same sample rate (and, for BRIRs, the same window) share one copy, which is also reused after
// the graph is rebuilt. BRTTrimResourceCache frees the copies no model uses any more.

UNITY_AUDIODSP_EXPORT_API
bool BRTLoadHRTF (const char* listenerModelID, const char* hrtfFile);

UNITY_AUDIODSP_EXPORT_API
bool BRTLoadNearFieldCompensationFilter (const char* listenerModelID, const char* nfcFile);

/** window may be null, for no fades. */
UNITY_AUDIODSP_EXPORT_API
bool BRTLoadBRIR (const char* listenerModelID, const char* brirFile, const BRTUnity::BRIRWindow* window);

UNITY_AUDIODSP_EXPORT_API
void BRTTrimResourceCache();

/** Describes a SOFA file's data. info->sampleRate is -1 if the file can't be read. */
UNITY_AUDIODSP_EXPORT_API
void BRTGetSofaInfo (const char* sofaFile, BRTUnity::SofaInfo* info);

UNITY_AUDIODSP_EXPORT_API
bool BRTLoadSourceDirectivityTF (const char* soundSourceID, const char* directivityFile);

UNITY_AUDIODSP_EXPORT_API
void BRTSetSourceDirectivityEnabled (const char* soundSourceID, bool enabled);

UNITY_AUDIODSP_EXPORT_API
bool BRTCreateSoundSource (const char* sourceId);

UNITY_AUDIODSP_EXPORT_API
bool BRTConnectSoundSource (const char* soundSourceID, const char* listenerModelID);

UNITY_AUDIODSP_EXPORT_API
void BRTReconnectAllSoundSources();
/**
 * Restricts the listener models a source feeds: those of listenerID (empty or null for every
 * listener), except the listener model IDs in excludedModelIDs, separated by newlines.
 */
UNITY_AUDIODSP_EXPORT_API
void BRTSetSourceRouting (const char* soundSourceID, const char* listenerID, const char* excludedModelIDs);

/**
 * Adds BRT's binaural mix to an interleaved stereo block of the AudioListener's output, from its
 * OnAudioFilterRead; caller identifies the AudioListener. Does nothing while a BRT Manager mixer
 * effect renders BRT instead, if another AudioListener has rendered this block, or if the block
 * doesn't match the BRT instance's sample rate and buffer size.
 */
UNITY_AUDIODSP_EXPORT_API
void BRTRenderListenerOutput (float* buffer, int length, int channels, int sampleRate, int caller);

#ifdef __cplusplus
}
#endif
