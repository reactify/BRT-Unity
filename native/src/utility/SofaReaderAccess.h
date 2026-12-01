#pragma once

#include <memory>
#include <string>
#include "BRTLibraryWrapper.h"

// Access to two private CSOFAReader methods, so that SOFA data can be resampled after the file
// is opened and before BRT reads it, without modifying BRT (see AppUtils::ReadFIRSofaFile).
//
// C++ lets an explicit template instantiation name private members, which is how
// SofaReaderAccess.cpp takes their addresses. If BRT changes these methods, that file stops
// compiling: update the signatures below to match include/Readers/SofaReader.hpp.
namespace SofaReaderAccess
{
    using ReadFIRDataTypeMethod = bool (BRTReaders::CSOFAReader::*) (
        BRTReaders::CLibMySOFALoader& loader, const std::string& sofafile, const std::string& sourceUrl,
        std::shared_ptr<BRTServices::CServicesBase>& data, int resamplingStep,
        BRTServices::TEXTRAPOLATION_METHOD extrapolationMethod,
        float fadeInBegin, float riseTime, float fadeOutCutoff, float fallTime);

    using ReadDirectivityDataTypeMethod = bool (BRTReaders::CSOFAReader::*) (
        BRTReaders::CLibMySOFALoader& loader, const std::string& sofafile, const std::string& sourceUrl,
        std::shared_ptr<BRTServices::CServicesBase>& data, int resamplingStep,
        BRTServices::TEXTRAPOLATION_METHOD extrapolationMethod);

    /** CSOFAReader::ReadFromSofaFIRDataType: reads HRTF or BRIR data from an opened SOFA file. */
    ReadFIRDataTypeMethod ReadFromSofaFIRDataType();

    /** CSOFAReader::ReadFromSofaDirectivityDataType: reads directivity data from an opened SOFA file. */
    ReadDirectivityDataTypeMethod ReadFromSofaDirectivityDataType();
}
