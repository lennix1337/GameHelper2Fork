// <copyright file="Mods.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace GameHelper.RemoteObjects.Components
{
    using System;
    using System.Collections.Generic;
    using GameHelper.RemoteEnums;
    using GameOffsets.Objects.Components;
    using ImGuiNET;

    /// <summary>
    ///     The <see cref="Mods" /> component in the entity.
    /// </summary>
    public class Mods : ComponentBase
    {
        /// <summary>
        ///     Initializes a new instance of the <see cref="Mods" /> class.
        /// </summary>
        /// <param name="address">address of the <see cref="Mods" /> component.</param>
        public Mods(IntPtr address)
            : base(address) { }

        /// <summary>
        ///     Gets a value indicating item rarity information.
        /// </summary>
        public Rarity Rarity { get; private set; } = Rarity.Normal;

        /// <summary>
        ///     Gets the item level (Mods + 0x240, verified via zword).
        /// </summary>
        public uint ItemLevel { get; private set; }

        /// <summary>
        ///     Gets the unidentified item tier (Mods + 0x248, verified via zword).
        /// </summary>
        public uint UnidentifiedItemTier { get; private set; }

        /// <summary>
        ///     Gets the fractured modifier count (Mods + 0x92, verified via zword).
        /// </summary>
        public byte FracturedModCount { get; private set; }

        /// <summary>
        ///     Gets whether this item has one or more fractured modifiers.
        /// </summary>
        public bool IsFractured => this.FracturedModCount > 0;

        /// <summary>
        ///     Gets whether this item is identified (Mods + 0x90 != 0, or Normal rarity).
        /// </summary>
        public bool IsIdentified { get; private set; } = true;

        /// <summary>
        ///     Gets whether this item is mirrored (Mods + 0x264 != 0, verified via zword).
        /// </summary>
        public bool IsMirrored { get; private set; }

        /// <summary>
        ///     Gets the mods and their values of the entity.
        ///     If a mod doesn't have a value, it will be represented by
        ///     <see cref="float.NaN"/>.
        /// </summary>
        public List<(string name, (float value0, float value1) values)>
            ImplicitMods = new(),
            ExplicitMods = new(),
            EnchantMods = new(),
            HellscapeMods = new();

        /// <inheritdoc />
        protected override void CleanUpData()
        {
            base.CleanUpData();
            this.Rarity = Rarity.Normal;
            this.ItemLevel = 0;
            this.UnidentifiedItemTier = 0;
            this.FracturedModCount = 0;
            this.IsIdentified = true;
            this.IsMirrored = false;
            this.ImplicitMods.Clear();
            this.ExplicitMods.Clear();
            this.EnchantMods.Clear();
            this.HellscapeMods.Clear();
        }

        /// <summary>
        ///     Converts the <see cref="Mods" /> class data to ImGui.
        /// </summary>
        internal override void ToImGui()
        {
            base.ToImGui();
            ImGui.Text($"Rarity: {this.Rarity} | ilvl: {this.ItemLevel} | UnidTier: {this.UnidentifiedItemTier} | Fractured: {this.FracturedModCount} | Id: {this.IsIdentified} | Mirrored: {this.IsMirrored}");
            ObjectMagicProperties.ModsToImGui("ImplicitMods", this.ImplicitMods);
            ObjectMagicProperties.ModsToImGui("ExplicitMods", this.ExplicitMods);
            ObjectMagicProperties.ModsToImGui("EnchantMods", this.EnchantMods);
            ObjectMagicProperties.ModsToImGui("HellscapeMods", this.HellscapeMods);
        }

        /// <inheritdoc />
        protected override void UpdateData(bool hasAddressChanged)
        {
            var reader = Core.Process.Handle;
            var data = reader.ReadMemory<ModsOffsets>(this.Address);
            this.OwnerEntityAddress = data.Header.EntityPtr;
            this.Rarity = (Rarity)data.Details0.Rarity;
            this.ItemLevel = data.ItemLevel;
            this.UnidentifiedItemTier = data.UnidentifiedItemTier;
            this.FracturedModCount = data.Details0.FracturedModCount;
            this.IsIdentified = this.Rarity == Rarity.Normal || data.Details0.IsIdentified != 0;
            this.IsMirrored = data.IsMirrored != 0;

            if (hasAddressChanged)
            {
                this.ImplicitMods.Clear();
                this.ExplicitMods.Clear();
                this.EnchantMods.Clear();
                this.HellscapeMods.Clear();
                ObjectMagicProperties.AddToMods(this.ImplicitMods, reader.ReadStdVector<ModArrayStruct>(data.Details0.Mods.ImplicitMods));
                ObjectMagicProperties.AddToMods(this.ExplicitMods, reader.ReadStdVector<ModArrayStruct>(data.Details0.Mods.ExplicitMods));
                ObjectMagicProperties.AddToMods(this.EnchantMods, reader.ReadStdVector<ModArrayStruct>(data.Details0.Mods.EnchantMods));
                ObjectMagicProperties.AddToMods(this.HellscapeMods, reader.ReadStdVector<ModArrayStruct>(data.Details0.Mods.HellscapeMods));
                ObjectMagicProperties.AddToMods(this.HellscapeMods, reader.ReadStdVector<ModArrayStruct>(data.Details0.Mods.CrucibleMods));
            }
        }
    }
}