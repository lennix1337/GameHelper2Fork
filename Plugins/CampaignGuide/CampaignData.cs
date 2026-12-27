// <copyright file="CampaignData.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace CampaignGuide
{
    using System;

    public sealed record CampaignStep(
        int Act,
        string ZoneName,
        string Objective,
        string PermanentBonus,
        string NextZone);

    /// <summary>
    ///     PoE 2 campaign zone checklist highlighting key objectives and permanent character bonuses.
    /// </summary>
    public static class CampaignData
    {
        private static readonly CampaignStep[] Steps =
        {
            // Act 1
            new(1, "The Riverbank", "Defeat the Bloated Miller and enter Clearfell Encampment.", "", "Clearfell Encampment"),
            new(1, "Clearfell", "Defeat Beira of the Rotten Pack.", "+10% Cold Resistance (Head of the Winter Wolf)", "Mud Burrow / The Grelwood"),
            new(1, "Mud Burrow", "Defeat The Devourer (optional early boss).", "", "The Grelwood"),
            new(1, "The Grelwood", "Find the Tree of Souls, Brambleghast, and activate the waypoint.", "", "The Red Vale / The Grim Tangle"),
            new(1, "The Red Vale", "Activate 3 Obelisks and defeat The Rust King for the Runed Golem quest.", "", "The Grelwood"),
            new(1, "The Grim Tangle", "Defeat the Druid of the Rotten Pack (optional).", "", "Cemetery of the Eternals"),
            new(1, "Cemetery of the Eternals", "Clear both tombs (Mausoleum & Tomb of the Consort) to open the Memorial Gate.", "", "Hunting Grounds"),
            new(1, "Hunting Grounds", "Defeat The Crowbell and find Freythorn / Ogham Farmlands.", "+2 Weapon Set Passive Points (Crowbell)", "Freythorn / Ogham Farmlands"),
            new(1, "Freythorn", "Complete 3 Rituals and defeat The King in the Mists.", "+30 Spirit (Gembloom Skull)", "Hunting Grounds"),
            new(1, "Ogham Farmlands", "Find Una's Lute.", "+2 Weapon Set Passive Points (Una's Lute)", "Ogham Village"),
            new(1, "Ogham Village", "Find Renly's Tools and defeat The Executioner.", "Salvage Bench (Renly's Tools)", "The Manor Ramparts"),
            new(1, "Ogham Manor", "Find Candlemass and defeat Count Geonor.", "+20 Maximum Life (Candlemass)", "Act 2: Vastiri Outskirts"),

            // Act 2
            new(2, "Vastiri Outskirts", "Defeat Rathbreaker.", "", "The Ardura Caravan"),
            new(2, "Mawdun Quarry", "Find the Mine Shaft exit.", "", "Mawdun Mine"),
            new(2, "Mawdun Mine", "Defeat Rudja, the Dread Engineer.", "", "The Ardura Caravan"),
            new(2, "Traitor's Passage", "Defeat Balbala to unlock Trial of the Sekhemas.", "First Ascendancy Trial access", "The Halani Gates"),
            new(2, "Keth", "Defeat Kabala, Constrictor Queen and find the Sun Clan Relic.", "+2 Weapon Set Passive Points (Kabala)", "The Lost City"),
            new(2, "The Lost City", "Cross to Buried Shrines.", "", "Buried Shrines"),
            new(2, "Buried Shrines", "Defeat Azarian, the Forsaken Son and claim the Essence of Water.", "", "The Ardura Caravan"),
            new(2, "The Bone Pits", "Defeat Ekbab & Iktab and find the Horn of the Vastiri.", "", "The Ardura Caravan"),
            new(2, "Valley of the Titans", "Find 3 Ancient Seals and choose a permanent medallion buff.", "+30% Charm Charges / +15% Charm Effect", "The Titan Grotto"),
            new(2, "The Titan Grotto", "Defeat Zalmarath, the Colossus.", "", "The Ardura Caravan"),
            new(2, "Deshar", "Find the Final Letter (turn in to Shambrin).", "+2 Weapon Set Passive Points (Final Letter)", "Path of Mourning"),
            new(2, "The Spires of Deshar", "Find the Sisters of Garukhan shrine and defeat Tor Gul.", "+10% Lightning Resistance (Sisters of Garukhan)", "The Dreadnought"),
            new(2, "The Dreadnought Vanguard", "Defeat Jamanra, the Abomination.", "", "Act 3: Sandswept Marsh"),

            // Act 3
            new(3, "Sandswept Marsh", "Follow the path to Ziggurat Encampment.", "", "Ziggurat Encampment"),
            new(3, "Jungle Ruins", "Defeat Mighty Silverfist and find Venom Crypts.", "+2 Weapon Set Passive Points (Silverfist)", "Infested Barrens"),
            new(3, "The Venom Crypts", "Collect the Corpse-snake Venom for Servi's permanent draught.", "Choose: Stun / Ailment / Mana Regen", "Jungle Ruins"),
            new(3, "Infested Barrens", "Activate the waypoint and locate Azak Bog & Chimeral Wetlands.", "", "Azak Bog / Chimeral Wetlands"),
            new(3, "The Azak Bog", "Defeat Ignagduk, the Bog Witch.", "+30 Spirit (Gemrot Skull)", "Infested Barrens"),
            new(3, "The Chimeral Wetlands", "Defeat Xyclucian, the Chimera (unlocks Temple of Chaos).", "Second Ascendancy Trial access", "Jiquani's Machinarium"),
            new(3, "Jiquani's Machinarium", "Collect Small Soul Cores and defeat Blackjaw, the Remnant.", "+10% Fire Resistance (Blackjaw)", "Jiquani's Sanctum"),
            new(3, "Jiquani's Sanctum", "Power 2 generators and defeat Zicoatl, Warden of the Core.", "", "The Matlan Waterways"),
            new(3, "The Matlan Waterways", "Pull the levers to drain the canal.", "", "The Drowned City"),
            new(3, "The Drowned City", "Locate The Molten Vault & Apex of Filth.", "Reforging Bench (Mektul)", "The Apex of Filth"),
            new(3, "The Apex of Filth", "Defeat The Queen of Filth.", "", "Temple of Kopec"),
            new(3, "Temple of Kopec", "Defeat Ketzuli, High Priest of the Sun.", "", "Utzaal"),
            new(3, "Utzaal", "Defeat Viper Napuatzi and retrieve the Sacrificial Heart.", "", "Aggorat"),
            new(3, "Aggorat", "Sacrifice the Sacrificial Heart at the Blood Altar.", "+2 Weapon Set Passive Points (Blood Altar)", "The Black Chambers"),
            new(3, "The Black Chambers", "Defeat Doryani, Royal Thaumaturge.", "", "Act 4: Kingsmarch"),

            // Act 4
            new(4, "Kingsmarch", "Hub town for Act 4. Talk to the NPCs to chart islands on the ship.", "", "Isle of Kin / Kedge Bay / Whakapanu Island"),
            new(4, "Isle of Kin", "Explore the island and locate Volcanic Warrens.", "", "Volcanic Warrens"),
            new(4, "Volcanic Warrens", "Clear the warrens and claim the island objective.", "", "Kingsmarch"),
            new(4, "Kedge Bay", "Follow the shoreline to Journey's End.", "", "Journey's End"),
            new(4, "Journey's End", "Defeat the area boss and recover the relic.", "", "Kingsmarch"),
            new(4, "Whakapanu Island", "Explore the island to reach Singing Caverns.", "", "Singing Caverns"),
            new(4, "Singing Caverns", "Clear the caverns and defeat the boss.", "", "Kingsmarch"),
            new(4, "Eye of Hinekora", "Advance into the Halls of the Dead.", "", "Halls of the Dead"),
            new(4, "Halls of the Dead", "Complete the trials inside the Halls.", "", "Trial of the Ancestors"),
            new(4, "Trial of the Ancestors", "Complete the Ancestors trial encounter.", "", "Kingsmarch"),
            new(4, "Abandoned Prison", "Find the path down to Solitary Confinement.", "", "Solitary Confinement"),
            new(4, "Solitary Confinement", "Defeat the prison boss.", "", "Kingsmarch"),
            new(4, "Shrike Island", "Clear Shrike Island for the Act 4 objective.", "", "Kingsmarch"),
            new(4, "Arastas", "Advance through Arastas toward The Excavation.", "", "The Excavation"),
            new(4, "The Excavation", "Clear The Excavation site.", "", "Ngakanu"),
            new(4, "Ngakanu", "Push into Heart of the Tribe.", "", "Heart of the Tribe"),
            new(4, "Heart of the Tribe", "Defeat the Act 4 boss in the Heart of the Tribe.", "", "Interlude / Endgame"),
            new(4, "Plunder's Point", "Optional Act 4 side zone.", "", "Kingsmarch"),
            new(4, "Brinerot Cove", "Optional Act 4 side zone.", "", "Kingsmarch"),
            new(4, "Isle of Decay", "Optional Act 4 side zone.", "", "Kingsmarch"),
        };

        public static CampaignStep? FindForArea(string? areaName)
        {
            if (string.IsNullOrWhiteSpace(areaName))
            {
                return null;
            }

            foreach (var step in Steps)
            {
                if (areaName.Equals(step.ZoneName, StringComparison.OrdinalIgnoreCase) ||
                    areaName.Contains(step.ZoneName, StringComparison.OrdinalIgnoreCase))
                {
                    return step;
                }
            }

            return null;
        }
    }
}
