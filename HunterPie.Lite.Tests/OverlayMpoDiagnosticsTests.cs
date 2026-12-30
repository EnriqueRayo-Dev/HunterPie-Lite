using HunterPie.Lite.Overlay;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Vortice.DXGI;

namespace HunterPie.Lite.Tests;

[TestClass]
public sealed class OverlayMpoDiagnosticsTests
{
    [TestMethod]
    [DataRow(null, true, OverlayMpoExperimentMode.Default)]
    [DataRow("", true, OverlayMpoExperimentMode.Default)]
    [DataRow("default", true, OverlayMpoExperimentMode.Default)]
    [DataRow("no-layered", true, OverlayMpoExperimentMode.NoLayered)]
    [DataRow("NO-LAYERED", true, OverlayMpoExperimentMode.NoLayered)]
    [DataRow("compact-alpha", true, OverlayMpoExperimentMode.CompactAlpha)]
    [DataRow("compact-hdr", true, OverlayMpoExperimentMode.CompactHdr)]
    [DataRow("compact-opaque", true, OverlayMpoExperimentMode.CompactOpaque)]
    [DataRow("compact-opaque-hdr", true, OverlayMpoExperimentMode.CompactOpaqueHdr)]
    [DataRow("compact-hdr10", true, OverlayMpoExperimentMode.CompactHdr10)]
    [DataRow("compact-static-gdi", true, OverlayMpoExperimentMode.CompactStaticGdi)]
    [DataRow("dcomp-virtual", true, OverlayMpoExperimentMode.DCompVirtual)]
    [DataRow("unknown-mode", false, OverlayMpoExperimentMode.Default)]
    public void TryParse_MapsAllCliModesCorrectly(string? input, bool expectedSuccess, OverlayMpoExperimentMode expectedMode)
    {
        bool ok = OverlayMpoExperimentModeExtensions.TryParse(input, out OverlayMpoExperimentMode mode);
        Assert.AreEqual(expectedSuccess, ok);
        Assert.AreEqual(expectedMode, mode);
    }

    [TestMethod]
    public void EvaluateMpoSupport_ReturnsTrueWhenScalingSupportedEvenIfLegacyFalse()
    {
        bool? supported = DirectCompositionSurface.EvaluateMpoSupport(
            bgra8: OverlaySupportFlags.Scaling,
            fp16: OverlaySupportFlags.None,
            r10g10b10a2: OverlaySupportFlags.None,
            legacySupportsOverlays: false);

        Assert.AreEqual(true, supported);
    }

    [TestMethod]
    public void EvaluateMpoSupport_ReturnsFalseWhenAllChecksReportNoneOrFalse()
    {
        bool? supported = DirectCompositionSurface.EvaluateMpoSupport(
            bgra8: OverlaySupportFlags.None,
            fp16: OverlaySupportFlags.None,
            r10g10b10a2: OverlaySupportFlags.None,
            legacySupportsOverlays: false);

        Assert.AreEqual(false, supported);
    }

    [TestMethod]
    public void EvaluateMpoSupport_ReturnsTrueWhenLegacyTrue()
    {
        bool? supported = DirectCompositionSurface.EvaluateMpoSupport(
            bgra8: OverlaySupportFlags.None,
            fp16: OverlaySupportFlags.None,
            r10g10b10a2: OverlaySupportFlags.None,
            legacySupportsOverlays: true);

        Assert.AreEqual(true, supported);
    }

    [TestMethod]
    public void EvaluateMpoSupport_ReturnsTrueWhenFp16OrR10SupportsDirect()
    {
        Assert.AreEqual(true, DirectCompositionSurface.EvaluateMpoSupport(
            OverlaySupportFlags.None,
            OverlaySupportFlags.Direct,
            OverlaySupportFlags.None,
            false));

        Assert.AreEqual(true, DirectCompositionSurface.EvaluateMpoSupport(
            OverlaySupportFlags.None,
            OverlaySupportFlags.None,
            OverlaySupportFlags.Direct,
            false));
    }

    [TestMethod]
    public void ModeFlags_MatchExpectedExperimentMatrix()
    {
        Assert.IsTrue(OverlayMpoExperimentMode.Default.UseLayeredStyle());
        Assert.IsFalse(OverlayMpoExperimentMode.NoLayered.UseLayeredStyle());
        Assert.IsTrue(OverlayMpoExperimentMode.NoLayered.UseNoRedirectionBitmap());
        Assert.IsFalse(OverlayMpoExperimentMode.NoLayered.IsCompactWindow());

        Assert.IsTrue(OverlayMpoExperimentMode.CompactAlpha.IsCompactWindow());
        Assert.IsFalse(OverlayMpoExperimentMode.CompactAlpha.UseHwndSwapChain());
        Assert.IsFalse(OverlayMpoExperimentMode.CompactAlpha.UseHdrFloat16());

        Assert.IsTrue(OverlayMpoExperimentMode.CompactHdr.IsCompactWindow());
        Assert.IsTrue(OverlayMpoExperimentMode.CompactHdr.UseHdrFloat16());
        Assert.IsFalse(OverlayMpoExperimentMode.CompactHdr.UseHwndSwapChain());

        Assert.IsTrue(OverlayMpoExperimentMode.CompactOpaque.IsCompactWindow());
        Assert.IsTrue(OverlayMpoExperimentMode.CompactOpaque.UseHwndSwapChain());
        Assert.IsFalse(OverlayMpoExperimentMode.CompactOpaque.UseNoRedirectionBitmap());

        Assert.IsTrue(OverlayMpoExperimentMode.CompactOpaqueHdr.UseHwndSwapChain());
        Assert.IsTrue(OverlayMpoExperimentMode.CompactOpaqueHdr.UseHdrFloat16());

        Assert.IsTrue(OverlayMpoExperimentMode.CompactHdr10.IsCompactWindow());
        Assert.IsTrue(OverlayMpoExperimentMode.CompactHdr10.UseHwndSwapChain());
        Assert.IsTrue(OverlayMpoExperimentMode.CompactHdr10.UseHdr10Pq());
        Assert.IsFalse(OverlayMpoExperimentMode.CompactHdr10.UseHdrFloat16());
        Assert.IsFalse(OverlayMpoExperimentMode.CompactHdr10.UseNoRedirectionBitmap());

        Assert.IsTrue(OverlayMpoExperimentMode.CompactStaticGdi.IsCompactWindow());
        Assert.IsTrue(OverlayMpoExperimentMode.CompactStaticGdi.UseStaticGdiOnly());
        Assert.IsFalse(OverlayMpoExperimentMode.CompactStaticGdi.UseHwndSwapChain());
        Assert.IsFalse(OverlayMpoExperimentMode.CompactStaticGdi.UseNoRedirectionBitmap());

        Assert.IsTrue(OverlayMpoExperimentMode.DCompVirtual.UseVirtualSurface());
        Assert.IsFalse(OverlayMpoExperimentMode.DCompVirtual.UseLayeredStyle());
        Assert.IsFalse(OverlayMpoExperimentMode.DCompVirtual.IsCompactWindow());
    }

    [TestMethod]
    public void DecodeRegistryLittleEndianInt_HandlesBinaryIntAndNullValues()
    {
        Assert.AreEqual(1, DirectCompositionSurface.DecodeRegistryLittleEndianInt(new byte[] { 1, 0, 0, 0 }));
        Assert.AreEqual(0, DirectCompositionSurface.DecodeRegistryLittleEndianInt(new byte[] { 0, 0, 0, 0 }));
        Assert.AreEqual(5, DirectCompositionSurface.DecodeRegistryLittleEndianInt(new byte[] { 0x05 }));
        Assert.AreEqual(1, DirectCompositionSurface.DecodeRegistryLittleEndianInt(1));
        Assert.AreEqual(0, DirectCompositionSurface.DecodeRegistryLittleEndianInt(0));
        Assert.IsNull(DirectCompositionSurface.DecodeRegistryLittleEndianInt(null));
        Assert.IsNull(DirectCompositionSurface.DecodeRegistryLittleEndianInt(Array.Empty<byte>()));
    }

    [TestMethod]
    [DataRow(1, 1, true)]
    [DataRow(null, 1, true)]
    [DataRow(0, 1, false)]
    [DataRow(1, 0, false)]
    [DataRow(1, null, false)]
    public void ShouldWarnShadowPlayDesktopCapture_MatchesExpectedTruthTable(
        int? isShadowPlayEnabled,
        int? dwmEnabled,
        bool expected)
    {
        Assert.AreEqual(expected, DirectCompositionSurface.ShouldWarnShadowPlayDesktopCapture(isShadowPlayEnabled, dwmEnabled));
    }
}
