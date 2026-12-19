// -----------------------------------------------------------------------------
// Vendored from HarpoS7 (https://github.com/bonk-dev/HarpoS7), tag v1.2.0,
// commit 151b046053fd0f31c1ac06212fafc032f4ab25e0. MIT License, Copyright (c) 2024 bonk.
// Modified: namespaces renamed, types made internal. See ThirdParty/HarpoS7/LICENSE and
// THIRD-PARTY-NOTICES.md at the repository root. English comments only (upstream).
// -----------------------------------------------------------------------------
namespace OpenPEData.Online.S7CommPlus.ThirdParty.HarpoS7.Utilities.Auth;

/// <summary>
/// Public key family prefix read from the ServerSession ObjectVariableTypeName
/// fingerprint in the CreateObject response.
/// </summary>
internal enum EPublicKeyFamily
{
    /// <summary>
    /// Siemens OMS <c>KeyFamilyCPU1500</c>; fingerprint prefix <c>00</c>.
    /// </summary>
    S71500 = 0x00,
    
    /// <summary>
    /// Siemens OMS <c>KeyFamilyCPU1200</c>; fingerprint prefix <c>01</c>.
    /// </summary>
    S71200 = 0x01,
    
    /// <summary>
    /// Siemens OMS <c>KeyFamilyVPLC</c>; fingerprint prefix <c>03</c>. Used by PLCSIM/VPLC targets.
    /// </summary>
    PlcSim = 0x03
}
