// SPDX-License-Identifier: AGPL-3.0-only
namespace MODAC2.Server;

/// <summary>A point in the world: cell, position inside its block, heading in 255ths of a turn.</summary>
internal sealed record Placement(uint Cell, float X, float Y, float Z, byte Heading);
