namespace Senal
{
    /// <summary>
    /// Códec IMA ADPCM de 4 bits: 16 kHz mono = 8 KB/s por persona que habla.
    /// Cada paquete lleva el estado al principio, así que se puede perder uno sin romper los siguientes.
    /// Se puede cambiar por Opus o por la API de voz de Steam sin tocar el resto (ver VoiceNet).
    /// </summary>
    public static class ImaAdpcm
    {
        static readonly int[] IndexTable = { -1, -1, -1, -1, 2, 4, 6, 8, -1, -1, -1, -1, 2, 4, 6, 8 };
        static readonly int[] StepTable =
        {
            7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31, 34, 37, 41, 45, 50, 55, 60, 66, 73, 80, 88, 97,
            107, 118, 130, 143, 157, 173, 190, 209, 230, 253, 279, 307, 337, 371, 408, 449, 494, 544, 598, 658, 724, 796,
            876, 963, 1060, 1166, 1282, 1411, 1552, 1707, 1878, 2066, 2272, 2499, 2749, 3024, 3327, 3660, 4026, 4428, 4871,
            5358, 5894, 6484, 7132, 7845, 8630, 9493, 10442, 11487, 12635, 13899, 15289, 16818, 18500, 20350, 22385, 24623,
            27086, 29794, 32767
        };

        public struct State { public int predictor; public int index; }

        public const int HeaderBytes = 3;
        public static int EncodedSize(int samples) => HeaderBytes + (samples + 1) / 2;

        /// <summary>Codifica <paramref name="count"/> muestras. Devuelve los bytes escritos.</summary>
        public static int Encode(float[] pcm, int count, ref State st, byte[] output)
        {
            short p = (short)st.predictor;
            output[0] = (byte)(p & 0xFF);
            output[1] = (byte)((p >> 8) & 0xFF);
            output[2] = (byte)st.index;
            int o = HeaderBytes;
            for (int i = 0; i < count; i++)
            {
                int sample = (int)(System.Math.Max(-1f, System.Math.Min(1f, pcm[i])) * 32767f);
                int diff = sample - st.predictor;
                int nibble = 0;
                if (diff < 0) { nibble = 8; diff = -diff; }
                int step = StepTable[st.index];
                int vpdiff = step >> 3;
                if (diff >= step) { nibble |= 4; diff -= step; vpdiff += step; }
                step >>= 1;
                if (diff >= step) { nibble |= 2; diff -= step; vpdiff += step; }
                step >>= 1;
                if (diff >= step) { nibble |= 1; vpdiff += step; }
                st.predictor += (nibble & 8) != 0 ? -vpdiff : vpdiff;
                if (st.predictor > 32767) st.predictor = 32767; else if (st.predictor < -32768) st.predictor = -32768;
                st.index += IndexTable[nibble];
                if (st.index < 0) st.index = 0; else if (st.index > 88) st.index = 88;

                if ((i & 1) == 0) output[o] = (byte)nibble;
                else { output[o] |= (byte)(nibble << 4); o++; }
            }
            if ((count & 1) == 1) o++;
            return o;
        }

        /// <summary>Decodifica un paquete hecho con Encode.</summary>
        public static void Decode(byte[] input, int count, float[] pcm)
        {
            int predictor = (short)(input[0] | (input[1] << 8));
            int index = input[2];
            if (index > 88) index = 88;
            int o = HeaderBytes;
            for (int i = 0; i < count; i++)
            {
                int nibble = (i & 1) == 0 ? (input[o] & 0x0F) : ((input[o] >> 4) & 0x0F);
                if ((i & 1) == 1) o++;
                int step = StepTable[index];
                int vpdiff = step >> 3;
                if ((nibble & 4) != 0) vpdiff += step;
                if ((nibble & 2) != 0) vpdiff += step >> 1;
                if ((nibble & 1) != 0) vpdiff += step >> 2;
                predictor += (nibble & 8) != 0 ? -vpdiff : vpdiff;
                if (predictor > 32767) predictor = 32767; else if (predictor < -32768) predictor = -32768;
                index += IndexTable[nibble];
                if (index < 0) index = 0; else if (index > 88) index = 88;
                pcm[i] = predictor / 32768f;
            }
        }
    }
}
