using Overcore.Components;
using Overcore.Core;
using Overcore.Rendering;
using Overcore.Rendering.Culling;
using Overcore.Rendering.Shadows;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Veldrid;
using Veldrid.SPIRV;

namespace Overcore;

internal sealed class SceneRendererShadows
{
    private readonly SceneRenderer _renderer;
    internal SceneRendererShadows(SceneRenderer renderer) { _renderer = renderer; }

    internal void UploadShadowProperties(CommandList commandList, ShadowFrame frame, Vector3 cameraForward)
    {
        Vector4[] data = new Vector4[22];
        for (int cascade = 0; cascade < 4; cascade++)
        {
            Matrix4x4 matrix = cascade < frame.Cascades.Count
                ? frame.Cascades[cascade].LightViewProjection
                : Matrix4x4.Identity;
            int offset = cascade * 4;
            data[offset] = new Vector4(matrix.M11, matrix.M12, matrix.M13, matrix.M14);
            data[offset + 1] = new Vector4(matrix.M21, matrix.M22, matrix.M23, matrix.M24);
            data[offset + 2] = new Vector4(matrix.M31, matrix.M32, matrix.M33, matrix.M34);
            data[offset + 3] = new Vector4(matrix.M41, matrix.M42, matrix.M43, matrix.M44);
        }

        int count = frame.Enabled ? Math.Min(4, frame.Cascades.Count) : 0;
        for (int i = 0; i < count; i++)
            SetComponent(ref data[16], i, frame.Ranges[i].Far);

        Light? light = frame.Enabled ? frame.Light : null;
        data[17] = light is null
            ? Vector4.Zero
            : new Vector4(frame.Settings.Distance, light.ShadowStrength, light.ShadowBias, light.ShadowNormalBias);
        float resolution = Math.Max(1, frame.Resolution);
        data[18] = new Vector4(1f / resolution, count, resolution, 0f);
        for (int i = 0; i < count; i++)
            SetComponent(ref data[19], i, frame.Cascades[i].TexelSize);
        data[20] = new Vector4(cameraForward, 0f);
        bool soft = light?.Shadows == ShadowType.Soft;
        data[21] = new Vector4(light?.ShadowNearPlane ?? 0f,
            soft ? Shadows.PcfTexels : 0f,
            soft ? Shadows.BlendBand : 0f,
            0f);
        commandList.UpdateBuffer(_renderer._shadowPropertiesBuffer, 0, data);

        static void SetComponent(ref Vector4 vector, int index, float value)
        {
            switch (index)
            {
                case 0: vector.X = value; break;
                case 1: vector.Y = value; break;
                case 2: vector.Z = value; break;
                case 3: vector.W = value; break;
            }
        }
    }

    internal void UploadLocalShadowProperties(CommandList commandList, ShadowFrame frame)
    {
        Vector4[] data = new Vector4[105];
        for (int matrixIndex = 0; matrixIndex < 24; matrixIndex++)
        {
            Matrix4x4 matrix = Matrix4x4.Identity;
            foreach (LocalShadowLight light in frame.LocalLights)
            {
                int face = matrixIndex - light.FirstLayer;
                if (face >= 0 && face < light.FaceCount)
                {
                    matrix = light.ViewProjections[face];
                    break;
                }
            }
            int offset = matrixIndex * 4;
            data[offset] = new Vector4(matrix.M11, matrix.M12, matrix.M13, matrix.M14);
            data[offset + 1] = new Vector4(matrix.M21, matrix.M22, matrix.M23, matrix.M24);
            data[offset + 2] = new Vector4(matrix.M31, matrix.M32, matrix.M33, matrix.M34);
            data[offset + 3] = new Vector4(matrix.M41, matrix.M42, matrix.M43, matrix.M44);
        }

        for (int index = 0; index < frame.LocalLights.Count && index < 4; index++)
        {
            LocalShadowLight light = frame.LocalLights[index];
            data[96 + index] = new Vector4(light.Type == LightType.Point ? 0f : 1f,
                light.LightIndex, light.FirstLayer, light.FaceCount);
            data[100 + index] = new Vector4(light.Strength, light.Bias, light.NormalBias,
                light.ShadowType == ShadowType.Soft ? 1f : 0f);
        }

        float resolution = Math.Max(1, frame.LocalResolution);
        data[104] = new Vector4(Math.Min(frame.LocalLights.Count, 4), 1f / resolution, resolution, 0f);
        commandList.UpdateBuffer(_renderer._localShadowPropertiesBuffer, 0, data);
    }
}
