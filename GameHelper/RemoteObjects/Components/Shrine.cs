// <copyright file="Shrine.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace GameHelper.RemoteObjects.Components
{
    using System;
    using System.Text;
    using GameOffsets.Objects.Components;
    using ImGuiNET;

    /// <summary>
    ///     The <see cref="Shrine" /> component in the entity (ShrineDatRowPtr verified via zword).
    /// </summary>
    public class Shrine : ComponentBase
    {
        private static readonly string[] HighValueKeywords =
        {
            "Greed", "Covetous", "Divine", "Acceleration", "Diamond",
            "Gloom", "Massive", "Fortune", "Echoing",
        };

        /// <summary>
        ///     Initializes a new instance of the <see cref="Shrine" /> class.
        /// </summary>
        /// <param name="address">address of the <see cref="Shrine" /> component.</param>
        public Shrine(IntPtr address)
            : base(address) { }

        /// <summary>
        ///     Gets a value indicating whether shrine is used or not.
        /// </summary>
        public bool IsUsed { get; private set; }

        /// <summary>
        ///     Gets the raw shrine ID read from Shrines.dat (+0x28 -> +0x00 UTF-16).
        /// </summary>
        public string? ShrineId { get; private set; }

        /// <summary>
        ///     Gets the compact display label for the shrine (e.g. "GREED", "ACCELERATION").
        /// </summary>
        public string? DisplayName { get; private set; }

        /// <summary>
        ///     Gets whether this shrine is a high-value shrine worth prioritizing.
        /// </summary>
        public bool IsHighValue { get; private set; }

        /// <inheritdoc />
        protected override void CleanUpData()
        {
            base.CleanUpData();
            this.IsUsed = false;
            this.ShrineId = null;
            this.DisplayName = null;
            this.IsHighValue = false;
        }

        /// <inheritdoc />
        internal override void ToImGui()
        {
            base.ToImGui();
            ImGui.Text($"Is Shrine Used: {this.IsUsed} | Id: {this.ShrineId ?? "(none)"} | Label: {this.DisplayName ?? "(none)"}");
        }

        /// <inheritdoc />
        protected override void UpdateData(bool hasAddressChanged)
        {
            var reader = Core.Process.Handle;
            var data = reader.ReadMemory<ShrineOffsets>(this.Address);
            this.OwnerEntityAddress = data.Header.EntityPtr;
            this.IsUsed = data.IsUsed;

            if (data.ShrineDatRowPtr != IntPtr.Zero && (long)data.ShrineDatRowPtr > 0x10000)
            {
                try
                {
                    var idPtr = reader.ReadMemory<IntPtr>(data.ShrineDatRowPtr);
                    if (idPtr != IntPtr.Zero && (long)idPtr > 0x10000)
                    {
                        var id = TryReadUtf16(idPtr);
                        if (!string.Equals(id, this.ShrineId, StringComparison.Ordinal))
                        {
                            this.ShrineId = id;
                            this.DisplayName = FormatShrineName(id);
                            this.IsHighValue = IsHighValueShrine(id);
                        }
                    }
                }
                catch
                {
                    // Transient pointer during unload/zone transition.
                }
            }
        }

        private static string? TryReadUtf16(IntPtr address)
        {
            var bytes = Core.Process.Handle.ReadMemoryArray<byte>(address, 256);
            for (var i = 0; i < bytes.Length - 1; i += 2)
            {
                if (bytes[i] == 0 && bytes[i + 1] == 0)
                {
                    return i == 0 ? null : Encoding.Unicode.GetString(bytes, 0, i);
                }
            }

            return null;
        }

        private static string? FormatShrineName(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return null;
            }

            var s = raw.Trim()
                .Replace("Lesser", string.Empty, StringComparison.OrdinalIgnoreCase)
                .Replace("Greater", string.Empty, StringComparison.OrdinalIgnoreCase)
                .Replace("Shrine", string.Empty, StringComparison.OrdinalIgnoreCase)
                .Replace("_", " ", StringComparison.Ordinal);

            var sb = new StringBuilder(s.Length + 4);
            for (var i = 0; i < s.Length; i++)
            {
                var c = s[i];
                if (i > 0 && char.IsUpper(c) && char.IsLower(s[i - 1]) && sb.Length > 0 && sb[^1] != ' ')
                {
                    sb.Append(' ');
                }

                if (c == ' ' && (sb.Length == 0 || sb[^1] == ' '))
                {
                    continue;
                }

                sb.Append(c);
            }

            var result = sb.ToString().Trim().ToUpperInvariant();
            if (result.Length > 16)
            {
                result = result.Substring(0, 16).TrimEnd();
            }

            return result.Length == 0 ? null : result;
        }

        private static bool IsHighValueShrine(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return false;
            }

            foreach (var kw in HighValueKeywords)
            {
                if (raw.Contains(kw, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
