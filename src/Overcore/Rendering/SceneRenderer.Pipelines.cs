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

public partial class SceneRenderer : IDisposable
{
    public void SetFramebuffer(Framebuffer framebuffer)
    {
        _pipeline?.Dispose();
        _doubleSidedPipeline?.Dispose();
        _transparentPipeline?.Dispose();
        _transparentDoubleSidedPipeline?.Dispose();
        _skinnedPipeline?.Dispose();
        _skinnedDoubleSidedPipeline?.Dispose();
        _skinnedTransparentPipeline?.Dispose();
        _skinnedTransparentDoubleSidedPipeline?.Dispose();
        _outlinePipeline?.Dispose();
        _skinnedOutlinePipeline?.Dispose();

        ResourceFactory factory = _graphicsDevice.ResourceFactory;

        // Pipeline for standard objects: writes to the stencil buffer.
        var mainDepthStencilState = new DepthStencilStateDescription(
            depthTestEnabled: true,
            depthWriteEnabled: true,
            comparisonKind: ComparisonKind.LessEqual,
            stencilTestEnabled: true,
            stencilFront: new StencilBehaviorDescription(
                fail: StencilOperation.Keep,
                pass: StencilOperation.Replace,
                depthFail: StencilOperation.Keep,
                comparison: ComparisonKind.Always),
            stencilBack: new StencilBehaviorDescription(StencilOperation.Keep, StencilOperation.Keep, StencilOperation.Keep, ComparisonKind.Always),
            stencilReadMask: 0xff,
            stencilWriteMask: 0xff,
            stencilReference: 1);

        DepthStencilStateDescription transparentDepthStencilState = new(
            depthTestEnabled: true,
            depthWriteEnabled: false,
            comparisonKind: ComparisonKind.LessEqual,
            stencilTestEnabled: false,
            stencilFront: new StencilBehaviorDescription(StencilOperation.Keep, StencilOperation.Keep, StencilOperation.Keep, ComparisonKind.Always),
            stencilBack: new StencilBehaviorDescription(StencilOperation.Keep, StencilOperation.Keep, StencilOperation.Keep, ComparisonKind.Always),
            stencilReadMask: 0,
            stencilWriteMask: 0,
            stencilReference: 0);
        BlendStateDescription transparentBlend = new(RgbaFloat.Black, new BlendAttachmentDescription(
            blendEnabled: true,
            sourceColorFactor: BlendFactor.SourceAlpha,
            destinationColorFactor: BlendFactor.InverseSourceAlpha,
            colorFunction: BlendFunction.Add,
            sourceAlphaFactor: BlendFactor.One,
            destinationAlphaFactor: BlendFactor.InverseSourceAlpha,
            alphaFunction: BlendFunction.Add));

        GraphicsPipelineDescription MakeMaterialPipeline(DepthStencilStateDescription depthState,
            BlendStateDescription blendState, FaceCullMode cullMode, bool skinned = false) => new()
        {
            BlendState = blendState,
            DepthStencilState = depthState,
            RasterizerState = new RasterizerStateDescription(cullMode, PolygonFillMode.Solid, FrontFace.Clockwise, true, false),
            PrimitiveTopology = PrimitiveTopology.TriangleList,
            ResourceLayouts = skinned
                ? new[] { _mvpLayout, TextureLayout, MaterialLayout, _environmentLayout, _shadowLayout, _boneLayout }
                : new[] { _mvpLayout, TextureLayout, MaterialLayout, _environmentLayout, _shadowLayout },
            ShaderSet = new ShaderSetDescription(new[] { _vertexLayout },
                skinned ? new[] { _skinnedVertexShader, _skinnedFragmentShader } : new[] { _vertexShader, _fragmentShader }),
            Outputs = framebuffer.OutputDescription
        };

        _pipeline = factory.CreateGraphicsPipeline(MakeMaterialPipeline(
            mainDepthStencilState, BlendStateDescription.SingleOverrideBlend, FaceCullMode.Back));
        _doubleSidedPipeline = factory.CreateGraphicsPipeline(MakeMaterialPipeline(
            mainDepthStencilState, BlendStateDescription.SingleOverrideBlend, FaceCullMode.None));
        _transparentPipeline = factory.CreateGraphicsPipeline(MakeMaterialPipeline(
            transparentDepthStencilState, transparentBlend, FaceCullMode.Back));
        _transparentDoubleSidedPipeline = factory.CreateGraphicsPipeline(MakeMaterialPipeline(
            transparentDepthStencilState, transparentBlend, FaceCullMode.None));
        _skinnedPipeline = factory.CreateGraphicsPipeline(MakeMaterialPipeline(
            mainDepthStencilState, BlendStateDescription.SingleOverrideBlend, FaceCullMode.Back, skinned: true));
        _skinnedDoubleSidedPipeline = factory.CreateGraphicsPipeline(MakeMaterialPipeline(
            mainDepthStencilState, BlendStateDescription.SingleOverrideBlend, FaceCullMode.None, skinned: true));
        _skinnedTransparentPipeline = factory.CreateGraphicsPipeline(MakeMaterialPipeline(
            transparentDepthStencilState, transparentBlend, FaceCullMode.Back, skinned: true));
        _skinnedTransparentDoubleSidedPipeline = factory.CreateGraphicsPipeline(MakeMaterialPipeline(
            transparentDepthStencilState, transparentBlend, FaceCullMode.None, skinned: true));

        // Pipeline for outlines: tests against the stencil buffer.
        var outlineDepthStencilState = new DepthStencilStateDescription(
            depthTestEnabled: true,
            depthWriteEnabled: false,
            comparisonKind: ComparisonKind.LessEqual,
            stencilTestEnabled: true,
            stencilFront: new StencilBehaviorDescription(
                fail: StencilOperation.Keep,
                pass: StencilOperation.Keep,
                depthFail: StencilOperation.Keep,
                comparison: ComparisonKind.NotEqual),
            stencilBack: new StencilBehaviorDescription(StencilOperation.Keep, StencilOperation.Keep, StencilOperation.Keep, ComparisonKind.Always),
            stencilReadMask: 0xff,
            stencilWriteMask: 0x00,
            stencilReference: 1);

        _outlinePipeline = factory.CreateGraphicsPipeline(new GraphicsPipelineDescription
        {
            BlendState = BlendStateDescription.SingleOverrideBlend,
            DepthStencilState = outlineDepthStencilState,
            RasterizerState = new RasterizerStateDescription(FaceCullMode.None, PolygonFillMode.Solid, FrontFace.Clockwise, true, false),
            PrimitiveTopology = PrimitiveTopology.TriangleList,
            ResourceLayouts = new[] { _mvpLayout },
            ShaderSet = new ShaderSetDescription(new[] { _vertexLayout }, new[] { _outlineVertexShader, _outlineFragmentShader }),
            Outputs = framebuffer.OutputDescription
        });
        _skinnedOutlinePipeline = factory.CreateGraphicsPipeline(new GraphicsPipelineDescription
        {
            BlendState = BlendStateDescription.SingleOverrideBlend,
            DepthStencilState = outlineDepthStencilState,
            RasterizerState = new RasterizerStateDescription(FaceCullMode.None, PolygonFillMode.Solid, FrontFace.Clockwise, true, false),
            PrimitiveTopology = PrimitiveTopology.TriangleList,
            ResourceLayouts = new[] { _mvpLayout, _boneLayout },
            ShaderSet = new ShaderSetDescription(new[] { _vertexLayout }, new[] { _skinnedOutlineVertexShader, _skinnedOutlineFragmentShader }),
            Outputs = framebuffer.OutputDescription
        });
    }
}
