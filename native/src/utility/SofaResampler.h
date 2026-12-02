#pragma once

#include <algorithm>
#include <cmath>
#include <cstdlib>
#include <string>
#include <vector>

#include <Readers/LibMySofaLoader.hpp>

// Sample-rate conversion of SOFA FIR data (HRTFs, BRIRs, directivities), so resources can be
// used at any output sample rate.
namespace SofaResampler
{
    namespace detail
    {
        // Zeroth-order modified Bessel function of the first kind (for the Kaiser window)
        inline double BesselI0 (double x)
        {
            double sum = 1.0, term = 1.0;
            const double halfX = 0.5 * x;
            for (int k = 1; k < 64; ++k)
            {
                term *= (halfX / k) * (halfX / k);
                sum += term;
                if (term < 1e-12 * sum)
                    break;
            }
            return sum;
        }

        inline double Sinc (double x)
        {
            constexpr double pi = 3.14159265358979323846;
            if (std::abs (x) < 1e-12)
                return 1.0;
            const double px = pi * x;
            return std::sin (px) / px;
        }

        /** Kaiser-windowed sinc kernel, tabulated with linear interpolation. */
        class Kernel
        {
        public:
            Kernel (double cutoff, double halfWidth, double beta)
              : halfWidth (halfWidth)
            {
                const size_t size = (size_t) std::ceil (halfWidth * oversampling) + 2;
                table.resize (size);
                const double windowNorm = 1.0 / BesselI0 (beta);

                for (size_t i = 0; i < size; ++i)
                {
                    const double x = (double) i / oversampling;
                    const double u = std::min (1.0, x / halfWidth);
                    const double window = BesselI0 (beta * std::sqrt (1.0 - u * u)) * windowNorm;
                    table[i] = Sinc (2.0 * cutoff * x) * window;
                }
                table[size - 1] = 0.0;
            }

            double operator() (double x) const
            {
                const double pos = std::abs (x) * oversampling;
                const size_t i = (size_t) pos;
                if (i + 1 >= table.size())
                    return 0.0;
                const double frac = pos - (double) i;
                return table[i] + (table[i + 1] - table[i]) * frac;
            }

        private:
            static constexpr double oversampling = 512.0;
            double halfWidth;
            std::vector<double> table;
        };
    }

    /** Number of output samples for an impulse response of inLength samples. */
    inline size_t ResampledLength (size_t inLength, double inRate, double outRate)
    {
        return std::max<size_t> (1, (size_t) std::ceil ((double) inLength * outRate / inRate));
    }

    /**
     * Band-limited (Kaiser-windowed sinc) resampling of an impulse response.
     *
     * The result is scaled by inRate / outRate so the filter keeps its frequency response:
     * an IR sampled at a higher rate has more taps contributing to the same output.
     */
    class ImpulseResponseResampler
    {
    public:
        ImpulseResponseResampler (double inRate, double outRate)
          : ratio (outRate / inRate),
            cutoff (0.5 * std::min (1.0, ratio) * rolloff),
            halfWidth (zeroCrossings / (2.0 * cutoff)),
            gain (2.0 * cutoff / ratio),
            kernel (cutoff, halfWidth, kaiserBeta)
        {
        }

        void Process (const float* in, size_t inLength, float* out, size_t outLength) const
        {
            for (size_t j = 0; j < outLength; ++j)
            {
                const double t = (double) j / ratio; // position in input samples
                const long first = std::max<long> (0, (long) std::ceil (t - halfWidth));
                const long last = std::min<long> ((long) inLength - 1, (long) std::floor (t + halfWidth));

                double acc = 0.0;
                for (long k = first; k <= last; ++k)
                    acc += in[k] * kernel (t - (double) k);

                out[j] = (float) (acc * gain);
            }
        }

    private:
        static constexpr double zeroCrossings = 32.0; // kernel half-width, in cutoff periods
        static constexpr double rolloff = 0.95;       // passband edge, relative to the lower Nyquist
        static constexpr double kaiserBeta = 8.6;     // ~ -85 dB stopband

        double ratio;      // output samples per input sample
        double cutoff;     // cycles per input sample
        double halfWidth;  // in input samples
        double gain;       // sinc normalisation and IR scaling
        detail::Kernel kernel;
    };

    inline void ResampleImpulseResponse (const float* in, size_t inLength, double inRate,
                                         float* out, size_t outLength, double outRate)
    {
        ImpulseResponseResampler (inRate, outRate).Process (in, inLength, out, outLength);
    }

    /**
     * Resamples the IRs and delays of a loaded FIR SOFA file in place and updates its
     * sampling rate, so BRT reads it as if it had been recorded at targetRate.
     */
    inline bool ResampleLoadedData (BRTReaders::CLibMySOFALoader& loader, int targetRate, std::string& error)
    {
        MYSOFA_HRTF* hrtf = loader.getHRTF();
        if (hrtf == nullptr || hrtf->DataSamplingRate.values == nullptr || hrtf->DataSamplingRate.elements < 1)
        {
            error = "SOFA file has no sampling rate";
            return false;
        }

        const double inRate = hrtf->DataSamplingRate.values[0];
        if (inRate <= 0.0 || targetRate <= 0)
        {
            error = "invalid sampling rate";
            return false;
        }
        if ((int) inRate == targetRate)
            return true;

        const size_t inLength = hrtf->N;
        if (inLength == 0 || hrtf->DataIR.values == nullptr || hrtf->DataIR.elements % inLength != 0)
        {
            error = "unexpected IR data layout";
            return false;
        }

        // DataIR is [M][R][(E)][N]: N is the innermost dimension, so every run of N values is one IR.
        const size_t numIRs = hrtf->DataIR.elements / inLength;
        const size_t outLength = ResampledLength (inLength, inRate, targetRate);

        float* resampled = (float*) std::malloc (numIRs * outLength * sizeof (float));
        if (resampled == nullptr)
        {
            error = "out of memory";
            return false;
        }

        const ImpulseResponseResampler resampler (inRate, targetRate);
        for (size_t i = 0; i < numIRs; ++i)
            resampler.Process (hrtf->DataIR.values + i * inLength, inLength, resampled + i * outLength, outLength);

        // libmysofa releases these arrays with free() in mysofa_close()
        std::free (hrtf->DataIR.values);
        hrtf->DataIR.values = resampled;
        hrtf->DataIR.elements = (unsigned int) (numIRs * outLength);
        hrtf->N = (unsigned int) outLength;

        // Delays are in samples
        const double ratio = targetRate / inRate;
        for (unsigned int i = 0; i < hrtf->DataDelay.elements; ++i)
            hrtf->DataDelay.values[i] = (float) (hrtf->DataDelay.values[i] * ratio);

        for (unsigned int i = 0; i < hrtf->DataSamplingRate.elements; ++i)
            hrtf->DataSamplingRate.values[i] = (float) targetRate;

        return true;
    }
}
