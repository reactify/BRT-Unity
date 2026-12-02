
#include <cmath>
#include <string>
#include "Logging.h"
#include "Parameters.h"
#include "SofaReaderAccess.h"
#include "SofaResampler.h"

#ifndef _APP_UTILS_HPP_
#define _APP_UTILS_HPP_

#define HRTFRESAMPLINGSTEP 15

class AppUtils
{
public:
    /** Describes a SOFA file's data. sampleRate is -1 if the file can't be read. */
    static BRTUnity::SofaInfo GetSofaInfo(const std::string& _filePath) {
        BRTUnity::SofaInfo info {};
        info.sampleRate = -1;

        BRTReaders::CLibMySOFALoader loader(_filePath);
        const MYSOFA_HRTF* hrtf = loader.getError() ? nullptr : loader.getHRTF();
        if (hrtf == nullptr)
            return info;

        info.sampleRate = loader.GetSamplingRate();
        info.measurements = (int) hrtf->M;
        info.receivers = (int) hrtf->R;
        info.emitters = (int) hrtf->E;
        info.samples = (int) hrtf->N;

        const std::string dataType = loader.GetDataType();
        info.isFIR = dataType == "FIR" || dataType == "FIR-E";

        if (info.isFIR && info.sampleRate > 0 && hrtf->N > 0 && hrtf->DataIR.values != nullptr && hrtf->DataIR.elements >= hrtf->N) {
            double energy = 0.0;
            for (unsigned int i = 0; i < hrtf->DataIR.elements; ++i)
                energy += (double) hrtf->DataIR.values[i] * hrtf->DataIR.values[i];
            const double impulseResponses = (double) (hrtf->DataIR.elements / hrtf->N);
            info.levelDb = (float) (10.0 * std::log10 (info.sampleRate * energy / impulseResponses + 1e-30));
        }
        return info;
    }

    /**
     * Reads FIR data (HRTF, BRIR or directivity) from a SOFA file the way CSOFAReader's public
     * Read*FromSofa methods do, but first resamples it to the output sample rate if the file
     * was recorded at another rate. BRT has no hook for this, so after opening the file we call
     * its private reading methods ourselves (see SofaReaderAccess.h).
     */
    static bool ReadFIRSofaFile(const std::string& _filePath, const std::string& kind
        , std::shared_ptr<BRTServices::CServicesBase> data, BRTServices::TServiceType serviceType
        , int spatialResolution, BRTServices::TEXTRAPOLATION_METHOD extrapolationMethod
        , float fadeInBegin = 0.0f, float riseTime = 0.0f, float fadeOutCutoff = 0.0f, float fallTime = 0.0f) {

        BRTReaders::CLibMySOFALoader loader(_filePath);
        if (const int error = loader.getError()) {
            BRT_Log (2, "Error reading " + kind + " SOFA file: " + loader.GetErrorName(error));
            return false;
        }

        const std::string dataType = loader.GetDataType();
        if (dataType != "FIR" && dataType != "FIR-E") {
            BRT_Log (2, "The " + kind + " SOFA file contains " + dataType + " data, not FIR data");
            return false;
        }
        const bool isDirectivity = serviceType == BRTServices::TServiceType::directivity_database_interpolated
                                || serviceType == BRTServices::TServiceType::directivity_database;
        // BRT 3.0.6 renamed SourceDirectivityFIR to SourceDirectivityIR, following the SOFA committee,
        // and only accepts the new name. The data is the same, so files using the old name (such as
        // the bundled directivity) are accepted too.
        const std::string convention = loader.GetSofaConvention();
        if (isDirectivity && convention != "SourceDirectivityIR" && convention != "SourceDirectivityFIR") {
            BRT_Log (2, "The " + kind + " SOFA file uses the " + convention + " convention, not SourceDirectivityIR");
            return false;
        }

        const int fileSampleRate = loader.GetSamplingRate();
        const int outputSampleRate = Common::CGlobalParameters().GetSampleRate();
        if (fileSampleRate != outputSampleRate) {
            BRT_Log (0, "Resampling " + kind + " SOFA file from " + std::to_string (fileSampleRate)
                        + " Hz to " + std::to_string (outputSampleRate) + " Hz");
            std::string error;
            if (!SofaResampler::ResampleLoadedData (loader, outputSampleRate, error)) {
                BRT_Log (2, "Error resampling " + kind + " SOFA file: " + error);
                return false;
            }
        }

        BRTReaders::CSOFAReader sofaReader;
        data->SetServiceType(serviceType);
        const bool result = isDirectivity
            ? (sofaReader.*SofaReaderAccess::ReadFromSofaDirectivityDataType())(loader, _filePath, "", data
                , spatialResolution, extrapolationMethod)
            : (sofaReader.*SofaReaderAccess::ReadFromSofaFIRDataType())(loader, _filePath, "", data
                , spatialResolution, extrapolationMethod, fadeInBegin, riseTime, fadeOutCutoff, fallTime);
        if (!result)
            BRT_Log (2, "Error reading " + kind + " data: " + sofaReader.GetLastError());
        return result;
    }

    static bool LoadHRTFSofaFile(const std::string & _filePath, std::shared_ptr<BRTServices::CSphericalInterpolatedFIRTable> hrtf) {

        BRT_Log (0, "Loading HRTF SOFA File.....");
        // As CSOFAReader::ReadHRTFFromSofa
        bool result = ReadFIRSofaFile (_filePath, "HRTF", hrtf, BRTServices::TServiceType::hrir_database_interpolated
            , HRTFRESAMPLINGSTEP, BRTServices::TEXTRAPOLATION_METHOD::nearest_point);
        if (result) {
            BRT_Log (0, "HRTF SOFA file loaded successfully.");
            return true;
        }
        else {
            BRT_Log (2, "Error loading HRTF SOFA file");
            return false;
        }
    }

    static bool LoadBRIRSofaFile(const std::string& _filePath, std::shared_ptr<BRTServices::CSphericalFIRTable> brir
        , float _fadeWindowThreshold, float _fadeInWindowRiseTime
        , float _fadeOutWindowThreshold, float _fadeOutWindowRiseTime) {

        BRT_Log (0, "Loading BRIR SOFA File.....");
        // As CSOFAReader::ReadBRIRFromSofa
        bool result = ReadFIRSofaFile (_filePath, "BRIR", brir, BRTServices::TServiceType::brir_database
            , 0, BRTServices::TEXTRAPOLATION_METHOD::none
            , _fadeWindowThreshold, _fadeInWindowRiseTime, _fadeOutWindowThreshold, _fadeOutWindowRiseTime);
        if (result) {
            BRT_Log (0, "BRIR SOFA file loaded successfully.");
            return true;
        }
        else {
            BRT_Log (2, "Error loading BRIR SOFA file");
            return false;
        }
    }

    static bool LoadNearFieldSOSFilter(std::string _ildFilePath, std::shared_ptr<BRTServices::CSphericalSOSTable> _sosFilter) {
            
        BRTReaders::CSOFAReader sofaReader;
        Common::CGlobalParameters globalParameters;

        int sampleRateInSOFAFile = sofaReader.GetSampleRateFromSofa(_ildFilePath);
        if (sampleRateInSOFAFile == -1) {
            BRT_Log (2, "No sample rate in ILD SOFA file");
            return false;
        }
        if (globalParameters.GetSampleRate() != sampleRateInSOFAFile)
        {
            // SOS filter coefficients are designed for one sample rate and can't be resampled.
            BRT_Log (2, "The sample rate of the ILD SOFA file (" + std::to_string (sampleRateInSOFAFile)
                        + " Hz) doesn't match the output sample rate (" + std::to_string (globalParameters.GetSampleRate())
                        + " Hz). Near-field compensation filters can't be resampled; use a file made for this rate.");
            return false;
        }
        
        BRT_Log (0, "Loading ILD SOFA File.....");
        bool result = sofaReader.ReadSOSFiltersFromSofa(_ildFilePath, _sosFilter);
        if (result) {
            BRT_Log (0, "ILD SOFA file loaded successfully: ");
            return true;
        }
        else {
            BRT_Log (2, "Error loading ILD SOFA file");;
            return false;
        }
    }
    
    static bool LoadDirectivityTFSofaFile(std::string _directivityFilePath, std::shared_ptr<BRTServices::CSphericalInterpolatedFIRTable> _directivityTF) {
            
        BRT_Log (0, "Loading DirectivityTF SOFA File.....");
        // As CSOFAReader::ReadDirectivityFromSofa
        bool result = ReadFIRSofaFile (_directivityFilePath, "DirectivityTF", _directivityTF
            , BRTServices::TServiceType::directivity_database_interpolated
            , HRTFRESAMPLINGSTEP, BRTServices::TEXTRAPOLATION_METHOD::nearest_point);
        if (result) {
            BRT_Log (0, "DirectivityTF SOFA file loaded successfully: ");
            return true;
        }
        else {
            BRT_Log (2, "Error loading DirectivityTF SOFA file");
            return false;
        }
    }
    
private:

};
#endif


template <class T>
void WriteLog (std::string logText, const T& value, std::string sourceID = "")
{
  #ifdef DEBUG_LOG_CATx
    std::ostringstream os;
    os << logtext << value;
    string fulltext = os.str();
    __android_log_print(ANDROID_LOG_DEBUG, "BRT", fulltext.c_str());
  #else
    std::cerr << logText << " " << value;
    std::cerr << " (source " << sourceID << ")";
    std::cerr << std::endl;
  #endif
}

inline Common::CTransform ComputeListenerTransformFromMatrix(float* listenerMatrix, float scale)
{
    // SET LISTENER POSITION

    // Inverted 4x4 listener matrix, as provided by Unity
    float L[16];
    for (int i = 0; i < 16; i++)
        L[i] = listenerMatrix[i];

    float listenerpos_x = -(L[0] * L[12] + L[1] * L[13] + L[2] * L[14]) * scale;    // From Unity documentation, if listener is rotated
    float listenerpos_y = -(L[4] * L[12] + L[5] * L[13] + L[6] * L[14]) * scale;    // From Unity documentation, if listener is rotated
    float listenerpos_z = -(L[8] * L[12] + L[9] * L[13] + L[10] * L[14]) * scale;    // From Unity documentation, if listener is rotated
    //float listenerpos_x = -L[12] * scale;    // If listener is not rotated
    //float listenerpos_y = -L[13] * scale;    // If listener is not rotated
    //float listenerpos_z = -L[14] * scale;    // If listener is not rotated
    Common::CTransform listenerTransform;
    listenerTransform.SetPosition(Common::CVector3(listenerpos_x, listenerpos_y, listenerpos_z));

    // SET LISTENER ORIENTATION

    //float w = 2 * sqrt(1.0f + L[0] + L[5] + L[10]);
    //float qw = w / 4.0f;
    //float qx = (L[6] - L[9]) / w;
    //float qy = (L[8] - L[2]) / w;
    //float qz = (L[1] - L[4]) / w;
    // http://forum.unity3d.com/threads/how-to-assign-matrix4x4-to-transform.121966/
    float tr = L[0] + L[5] + L[10];
    float w, qw, qx, qy, qz;
    if (tr > 0.0f)            // General case
    {
        w = sqrt(1.0f + tr) * 2.0f;
        qw = 0.25f * w;
        qx = (L[6] - L[9]) / w;
        qy = (L[8] - L[2]) / w;
        qz = (L[1] - L[4]) / w;
    }
    // Cases with w = 0
    else if ((L[0] > L[5]) && (L[0] > L[10]))
    {
        w = sqrt(1.0f + L[0] - L[5] - L[10]) * 2.0f;
        qw = (L[6] - L[9]) / w;
        qx = 0.25f * w;
        qy = -(L[1] + L[4]) / w;
        qz = -(L[8] + L[2]) / w;
    }
    else if (L[5] > L[10])
    {
        w = sqrt(1.0f + L[5] - L[0] - L[10]) * 2.0f;
        qw = (L[8] - L[2]) / w;
        qx = -(L[1] + L[4]) / w;
        qy = 0.25f * w;
        qz = -(L[6] + L[9]) / w;
    }
    else
    {
        w = sqrt(1.0f + L[10] - L[0] - L[5]) * 2.0f;
        qw = (L[1] - L[4]) / w;
        qx = -(L[8] + L[2]) / w;
        qy = -(L[6] + L[9]) / w;
        qz = 0.25f * w;
    }

    Common::CQuaternion unityQuaternion = Common::CQuaternion(qw, qx, qy, qz);
    listenerTransform.SetOrientation(unityQuaternion.Inverse());
    return listenerTransform;
}

inline Common::CTransform ComputeSourceTransformFromMatrix(float* M, float scale)
{
    Common::CTransform sourceTransform;

    // POSITION
    float x = M[12] * scale;
    float y = M[13] * scale;
    float z = M[14] * scale;

    sourceTransform.SetPosition(Common::CVector3(x, y, z));

    // ROTATION
    float tr = M[0] + M[5] + M[10];

    float qw, qx, qy, qz;

    if (tr > 0.0f)
    {
        float s = sqrtf(tr + 1.0f) * 2.0f;
        qw = 0.25f * s;
        qx = (M[6] - M[9]) / s;
        qy = (M[8] - M[2]) / s;
        qz = (M[1] - M[4]) / s;
    }
    else if (M[0] > M[5] && M[0] > M[10])
    {
        float s = sqrtf(1.0f + M[0] - M[5] - M[10]) * 2.0f;
        qw = (M[6] - M[9]) / s;
        qx = 0.25f * s;
        qy = (M[1] + M[4]) / s;
        qz = (M[2] + M[8]) / s;
    }
    else if (M[5] > M[10])
    {
        float s = sqrtf(1.0f + M[5] - M[0] - M[10]) * 2.0f;
        qw = (M[8] - M[2]) / s;
        qx = (M[1] + M[4]) / s;
        qy = 0.25f * s;
        qz = (M[6] + M[9]) / s;
    }
    else
    {
        float s = sqrtf(1.0f + M[10] - M[0] - M[5]) * 2.0f;
        qw = (M[1] - M[4]) / s;
        qx = (M[2] + M[8]) / s;
        qy = (M[6] + M[9]) / s;
        qz = 0.25f * s;
    }

    Common::CQuaternion q(qw, qx, qy, qz);
    sourceTransform.SetOrientation(q);

    return sourceTransform;
}
