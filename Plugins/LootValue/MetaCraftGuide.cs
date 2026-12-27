// <copyright file="MetaCraftGuide.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace LootValue
{
    using System;
    using System.Collections.Generic;
    using System.Numerics;
    using GameHelper.RemoteEnums;
    using GameHelper.RemoteObjects.Components;
    using GameHelper.RemoteObjects.States.InGameStateObjects;
    using ImGuiNET;

    internal sealed record MetaOrbEntry(
        string Name,
        string Category,
        string ValidTarget,
        string Effect,
        string ProTip,
        string PriceLookupKey);

    internal sealed record MetaCraftStep(
        int Number,
        string Title,
        string Instruction,
        string[] CurrenciesUsed,
        string Why);

    internal sealed record MetaCraftBlueprint(
        string Id,
        string Title,
        string SlotCategory,
        string MetaBuilds,
        string RecommendedBases,
        int MinIlvl,
        string TargetPrefixes,
        string TargetSuffixes,
        string AutoRollPatternsCsv,
        string[] PathKeywords,
        string[] BaseKeywords,
        MetaCraftStep[] Steps);

    /// <summary>
    ///     PoE2 1.0 Meta Crafting Guide backed by PoE2DB orb/omen/essence/desecration mechanics,
    ///     poe.ninja endgame item blueprints, and live Ex/Div pricing from PoeNinjaPriceFetcher.
    /// </summary>
    internal sealed class MetaCraftGuide
    {
        private static readonly string[] BlueprintCategories = { "Todos", "Armas", "Armaduras", "Acessorios", "Offhand" };
        private static readonly string[] OrbCategories = { "Todos", "Orbs", "Omens", "Essences/Abyss" };

        private int bpCatIndex;
        private string bpSearch = string.Empty;
        private int orbCatIndex;
        private string orbSearch = string.Empty;
        private string statusToast = string.Empty;
        private long statusToastUntilMs;

        public static readonly IReadOnlyList<MetaOrbEntry> OrbCatalog = new[]
        {
            // Core & Tiered Orbs (PoE2DB verified — NO Scouring or Alteration exist in PoE2)
            new MetaOrbEntry(
                "Orb of Transmutation",
                "Orbs",
                "Normal",
                "Sobe Normal para Magic com 1 mod aleatorio.",
                "Use em bases brancas ilvl 82+ antes de investir Essence/Regal (ou Greater/Perfect Transm).",
                "Orb of Transmutation"),
            new MetaOrbEntry(
                "Orb of Augmentation",
                "Orbs",
                "Magic (1 mod)",
                "Adiciona o 2o mod em um item Magic com slot livre.",
                "Barato para tentar 2 mods bons (ex.: +Phys% + Speed) antes de gastar Regal.",
                "Orb of Augmentation"),
            new MetaOrbEntry(
                "Regal Orb",
                "Orbs",
                "Magic",
                "Sobe Magic para Rare MANTENDO os mods atuais + adiciona 1 novo.",
                "Use quando os 2 mods azuis ja forem T1/T2. Diferente do Alchemy, preserva tudo.",
                "Regal Orb"),
            new MetaOrbEntry(
                "Orb of Alchemy",
                "Orbs",
                "Normal ou Magic",
                "Transforma Normal ou Magic em Rare com 4 mods NOVOS (descarta mods Magic).",
                "No PoE2 (0.3.1+/1.0) funciona direto em Waystones/Tablets azuis: 1 clique -> Rare 4m.",
                "Orb of Alchemy"),
            new MetaOrbEntry(
                "Exalted Orb",
                "Orbs",
                "Rare (<6 mods)",
                "Adiciona 1 novo mod aleatorio em um item Rare com affix livre.",
                "Sempre combine com Omen de Sinistral/Dextral para travar Prefix ou Suffix.",
                "Exalted Orb"),
            new MetaOrbEntry(
                "Greater Exalted Orb",
                "Orbs",
                "Rare (<6 mods)",
                "Adiciona 1 mod em Rare eliminando tiers baixos (maior ilvl minimo do mod).",
                "Otimo custo-beneficio em armas/armaduras ilvl 82+ antes de gastar Perfect.",
                "Greater Exalted Orb"),
            new MetaOrbEntry(
                "Perfect Exalted Orb",
                "Orbs",
                "Rare (<6 mods)",
                "Adiciona 1 mod de alto nivel (drop lvl 79+), cortando grande parte dos tiers ruins.",
                "Reserve para itens ja Fracturados ou com 4-5 mods T1/T2 + Omen direcional.",
                "Perfect Exalted Orb"),
            new MetaOrbEntry(
                "Chaos Orb",
                "Orbs",
                "Rare",
                "Remove 1 mod aleatorio e adiciona 1 novo mod aleatorio em Rare.",
                "Nunca use puro em item bom: combine com Omen of Whittling ou Erasure.",
                "Chaos Orb"),
            new MetaOrbEntry(
                "Greater Chaos Orb",
                "Orbs",
                "Rare",
                "Troca 1 mod aleatorio garantindo tier minimo mais alto no novo mod.",
                "Excelente com Omen of Whittling para subir tiers baixos sem brickar o item.",
                "Greater Chaos Orb"),
            new MetaOrbEntry(
                "Perfect Chaos Orb",
                "Orbs",
                "Rare",
                "Troca 1 mod aleatorio com piso de tier maximo (endgame mirror-tier).",
                "Use no ultimo affix teimoso junto de Omen of Whittling / Sinistral/Dextral Erasure.",
                "Perfect Chaos Orb"),
            new MetaOrbEntry(
                "Orb of Annulment",
                "Orbs",
                "Magic ou Rare",
                "Remove 1 mod aleatorio sem adicionar nada (abre slot de affix).",
                "Combine com Omen of Sinistral/Dextral Annulment ou Omen of Light (so Desecrated).",
                "Orb of Annulment"),
            new MetaOrbEntry(
                "Fracturing Orb",
                "Orbs",
                "Rare (4+ mods)",
                "Trava permanentemente 1 mod aleatorio no item (nao aceita outro fracture).",
                "Chance 1/4: so vale usar quando o item tiver 1 mod god-tier dificil (+3 Skill / T1 %Phys).",
                "Fracturing Orb"),
            new MetaOrbEntry(
                "Divine Orb",
                "Orbs",
                "Qualquer nao-Corrupt",
                "Rerola os valores numericos dentro do range de cada tier atual.",
                "Use somente depois que todos os 6 mods forem definitivos.",
                "Divine Orb"),
            new MetaOrbEntry(
                "Vaal Orb",
                "Orbs",
                "Qualquer nao-Corrupt",
                "Corrompe e TRAVA o item (implicits novos, upgrade T15->T16, ou brick).",
                "No endgame: T15 6m -> chance T16. Em gear BIS, so com backup ou socket pronto.",
                "Vaal Orb"),
            new MetaOrbEntry(
                "Orb of Chance",
                "Orbs",
                "Normal",
                "Tenta transformar base branca em Unique (ou destroi/vira Rare).",
                "Use apenas em bases chase (ex.: Stellar Amulet, Heavy Belt, Sapphire Ring).",
                "Orb of Chance"),
            new MetaOrbEntry(
                "Artificer's Orb",
                "Orbs",
                "Gear/Armas nao-Corrupt",
                "Adiciona socket de runa/soul core em equipamentos e armas.",
                "Faca sockets e quality (20%) ANTES de dar Vaal Orb.",
                "Artificer's Orb"),

            // Ritual Crafting Omens (PoE2DB verified)
            new MetaOrbEntry(
                "Omen of Sinistral Exaltation",
                "Omens",
                "Proximo Exalt",
                "Forca o proximo Exalted Orb a adicionar SOMENTE um Prefix.",
                "Sinistral = Esquerda = PREFIX. Essencial para fechar Phys%/ES%/+Spell%.",
                "Omen of Sinistral Exaltation"),
            new MetaOrbEntry(
                "Omen of Dextral Exaltation",
                "Omens",
                "Proximo Exalt",
                "Forca o proximo Exalted Orb a adicionar SOMENTE um Suffix.",
                "Dextral = Direita = SUFFIX. Ideal para Crit/Attack/Cast Speed/Resistencias.",
                "Omen of Dextral Exaltation"),
            new MetaOrbEntry(
                "Omen of Greater Exaltation",
                "Omens",
                "Proximo Exalt",
                "O proximo Exalted Orb adiciona DOIS mods aleatorios em vez de 1.",
                "Bom em itens com 2-3 mods T1 para acelerar craft com baixo custo.",
                "Omen of Greater Exaltation"),
            new MetaOrbEntry(
                "Omen of Homogenising Exaltation",
                "Omens",
                "Proximo Exalt",
                "Forca o proximo Exalted Orb a rolar mod que COMPARTILHA TAG com mods existentes.",
                "Um dos omens mais fortes do PoE2: bloqueie tags ruins e force Speed/Caster/Crit.",
                "Omen of Homogenising Exaltation"),
            new MetaOrbEntry(
                "Omen of Catalysing Exaltation",
                "Omens",
                "Joias com Catalyst",
                "Usa a quality dos Catalysts para aumentar muito o peso dos mods daquela tag.",
                "Aplique 20% Catalyst antes (ex.: Caster/Attribute) para forcar +Skills/Speed.",
                "Omen of Catalysing Exaltation"),
            new MetaOrbEntry(
                "Omen of Whittling",
                "Omens",
                "Proximo Chaos",
                "O proximo Chaos Orb remove o mod de MENOR nivel/tier do item.",
                "O rei do craft seguro: tira o lixo T8 sem arriscar seus mods T1/T2.",
                "Omen of Whittling"),
            new MetaOrbEntry(
                "Omen of Sinistral Erasure",
                "Omens",
                "Proximo Chaos",
                "O proximo Chaos Orb remove SOMENTE um Prefix.",
                "Use com Suffixes prontos para limpar Prefix ruim sem perder Speed/Crit/Res.",
                "Omen of Sinistral Erasure"),
            new MetaOrbEntry(
                "Omen of Dextral Erasure",
                "Omens",
                "Proximo Chaos",
                "O proximo Chaos Orb remove SOMENTE um Suffix.",
                "Use com Prefixes prontos (ex.: 900 ES ou Tri-Phys) para rerolar so Suffix.",
                "Omen of Dextral Erasure"),
            new MetaOrbEntry(
                "Omen of Sinistral Annulment",
                "Omens",
                "Proximo Annul",
                "O proximo Orb of Annulment remove SOMENTE um Prefix.",
                "Abre slot de Prefix sem risco aos Suffixes (e vice-versa antes de Essence/Bone).",
                "Omen of Sinistral Annulment"),
            new MetaOrbEntry(
                "Omen of Dextral Annulment",
                "Omens",
                "Proximo Annul",
                "O proximo Orb of Annulment remove SOMENTE um Suffix.",
                "Perfeito quando 3 Prefixes sao god-tier e um Suffix sobrou lixo.",
                "Omen of Dextral Annulment"),
            new MetaOrbEntry(
                "Omen of Sinistral Crystallisation",
                "Omens",
                "Proximo Perfect Essence",
                "Forca a Perfect Essence a remover um Prefix ao injetar o mod garantido.",
                "Controle total de qual lado perde mod na aplicacao da Perfect Essence.",
                "Omen of Sinistral Crystallisation"),
            new MetaOrbEntry(
                "Omen of Dextral Crystallisation",
                "Omens",
                "Proximo Perfect Essence",
                "Forca a Perfect Essence a remover um Suffix ao injetar o mod garantido.",
                "Mantem seus Prefixes T1 intactos ao aplicar Perfect Essence de Battle/Haste.",
                "Omen of Dextral Crystallisation"),

            // Essences & Abyssal Desecration (PoE2DB verified)
            new MetaOrbEntry(
                "Greater Essence",
                "Essences/Abyss",
                "Magic -> Rare",
                "Sobe Magic para Rare garantindo 1 mod especifico de tier alto.",
                "Regra PoE2: limite de 1 mod crafted/essence por item. Planeje qual sera o seu.",
                "Greater Essence of the Body"),
            new MetaOrbEntry(
                "Perfect Essence",
                "Essences/Abyss",
                "Rare",
                "Remove 1 mod aleatorio e adiciona 1 mod garantido de tier altissimo (ex.: Battle/Enhancement).",
                "Combine com Omen of Sinistral/Dextral Crystallisation para escolher o lado removido.",
                "Perfect Essence of Battle"),
            new MetaOrbEntry(
                "Preserved Jawbone",
                "Essences/Abyss",
                "Rare Weapon / Quiver",
                "Desecra arma ou aljava adicionando slot Abyssal (revele no Well of Souls).",
                "Fechamento meta do 6o mod em arcos, wands, crossbows, quarterstaves e quivers.",
                "Preserved Jawbone"),
            new MetaOrbEntry(
                "Preserved Rib",
                "Essences/Abyss",
                "Rare Armour",
                "Desecra Body/Helmet/Gloves/Boots adicionando mod Abyssal revelavel no Well of Souls.",
                "Use no final apos travar Prefix/Suffix de ES/MS/Res.",
                "Preserved Rib"),
            new MetaOrbEntry(
                "Preserved Collarbone",
                "Essences/Abyss",
                "Rare Amulet/Ring/Belt",
                "Desecra joias adicionando mod Abyssal revelavel no Well of Souls (id: Preserved Clavicle).",
                "O ultimo passo em amuletos +3/+4 Skill e Breach Rings.",
                "Preserved Collarbone"),
            new MetaOrbEntry(
                "Omen of Abyssal Echoes",
                "Essences/Abyss",
                "Proxima Desecration",
                "Da 1 reroll extra nas opcoes reveladas no Well of Souls.",
                "Consumido ao revelar, voce usando o reroll ou nao. Use so em item caro.",
                "Omen of Abyssal Echoes"),
            new MetaOrbEntry(
                "Omen of Light",
                "Essences/Abyss",
                "Proximo Annul",
                "O proximo Orb of Annulment remove SOMENTE o mod Desecrated.",
                "Permite tentar o mod Desecrated perfeito no Well of Souls varias vezes sem quebrar o item.",
                "Omen of Light"),
        };

        public static readonly IReadOnlyList<MetaCraftBlueprint> Blueprints = new[]
        {
            new MetaCraftBlueprint(
                "bow_phys_ele",
                "Endgame Phys / Ele Bow",
                "Armas",
                "Deadeye (Ice Shot / LA), Infiltrator (Gas Arrow)",
                "Dualstring Bow / Gemini Bow (+1 Arrow implicit)",
                82,
                "% Phys, Flat Phys, Hybrid %Phys/Acc (ou Flat Cold/Light)",
                "+Arrow / Attack Speed / Crit Chance / Crit Bonus",
                "Physical,Attack Speed,Critical,Projectile,Additional Arrow",
                new[] { "Bows", "Bow" },
                new[] { "Bow", "Dualstring", "Gemini" },
                new[]
                {
                    new MetaCraftStep(1, "Base ilvl 82+", "Compre base branca Dualstring/Gemini Bow ilvl 82+ (libera T1 %Phys/Flat).", Array.Empty<string>(), "ilvl 82+ destrava os maiores tiers de dano fisico."),
                    new MetaCraftStep(2, "Fundacao Magic", "Transmute + Augment ate acertar T1/T2 %Phys ou Flat Phys.", new[] { "Orb of Transmutation", "Orb of Augmentation" }, "Mais barato filtrar 1-2 mods T1 enquanto azul."),
                    new MetaCraftStep(3, "Essence / Regal", "Use Greater Essence (dano/phys) ou Regal Orb para subir a Rare mantendo os mods.", new[] { "Regal Orb" }, "Se acertar 3 mods T1/T2 fortes, vale considerar Fracturing Orb (1/4)."),
                    new MetaCraftStep(4, "Fechar Prefixes (Dano)", "Ative Omen of Sinistral Exaltation + Greater/Perfect Exalted Orb para forcar Prefix.", new[] { "Omen of Sinistral Exaltation", "Greater Exalted Orb" }, "Trava os slams no lado esquerdo (dano puro da arma)."),
                    new MetaCraftStep(5, "Fechar Suffixes (Speed/Crit)", "Use Omen of Dextral Exaltation + Exalted/Perfect Exalt. Limpe mod baixo com Omen of Whittling.", new[] { "Omen of Dextral Exaltation", "Exalted Orb", "Omen of Whittling" }, "Maximiza APS e Crit sem tocar nos Prefixes T1."),
                    new MetaCraftStep(6, "Desecration Final + Sockets", "Deixe 1 slot livre, aplique Preserved Jawbone (revele no Well of Souls) + 20% Quality + Artificer.", new[] { "Preserved Jawbone", "Artificer's Orb" }, "Completa o 6o mod com mod Abyssal de alto valor + runas."),
                }),

            new MetaCraftBlueprint(
                "wand_spell_5",
                "Endgame Spell Wand (+5 Skills)",
                "Armas",
                "Stormweaver, Lich, Blood Mage, Chronomancer",
                "Attuned / Siphoning / Withered Wand",
                81,
                "% Spell Damage, % Element/Chaos, Flat Mana/Gain as Extra",
                "+4/+5 Level of Spell Skills, Cast Speed, Crit for Spells",
                "Level of all,Spell Damage,Cast Speed,Critical",
                new[] { "Wands", "Wand" },
                new[] { "Wand", "Attuned", "Siphoning", "Withered" },
                new[]
                {
                    new MetaCraftStep(1, "Base ilvl 81+", "Base Attuned/Siphoning/Withered Wand ilvl 81+ (+5 Spell/Elemental Skills).", Array.Empty<string>(), "Abaixo de ilvl 81 perde o tier maximo de +Levels."),
                    new MetaCraftStep(2, "Cacar +4/+5 Skills", "Transmute/Augment ou compre base com +4/+5 Skills e trave com Fracturing Orb (opcional).", new[] { "Orb of Transmutation", "Orb of Augmentation", "Fracturing Orb" }, "+Skills e o mod mais raro e caro do slot."),
                    new MetaCraftStep(3, "Subir a Rare", "Aplique Regal Orb para manter +Skills (ou Greater Essence spell).", new[] { "Regal Orb" }, "Preserva o +Skills garantido ao entrar no Rare."),
                    new MetaCraftStep(4, "Forcar Caster Tags", "Combine Omen of Homogenising Exaltation + Greater/Perfect Exalted Orb.", new[] { "Omen of Homogenising Exaltation", "Perfect Exalted Orb" }, "Compartilha tag Caster/Elemental para puxar Spell%/Cast Speed/Crit."),
                    new MetaCraftStep(5, "Polimento", "Se entrar mod baixo, use Omen of Whittling + Greater/Perfect Chaos Orb.", new[] { "Omen of Whittling", "Chaos Orb" }, "Remove o menor tier preservando +Skills e Cast Speed."),
                    new MetaCraftStep(6, "Desecration + Quality", "Aplique Preserved Jawbone (Well of Souls) no 6o slot e finalize com Artificer's Orb.", new[] { "Preserved Jawbone", "Artificer's Orb" }, "Fecha 6 mods meta prontos pra socket de runas."),
                }),

            new MetaCraftBlueprint(
                "xbow_qstaff_melee",
                "Endgame Crossbow / Quarterstaff",
                "Armas",
                "Master at Arms, Invoker, Acolyte of Chayula",
                "Bombard Crossbow / Gothic or Slicing Quarterstaff",
                82,
                "T1 %Phys, T1 Flat Phys, Hybrid %Phys (ou Flat Ele)",
                "Attack Speed, +Melee/Proj Skills, Crit Chance/Bonus",
                "Physical,Attack Speed,Critical,Level of all",
                new[] { "Crossbow", "Quarterstaff" },
                new[] { "Crossbow", "Quarterstaff" },
                new[]
                {
                    new MetaCraftStep(1, "Base ilvl 82+", "Compre base branca de maior DPS base (Bombard Crossbow / Gothic Quarterstaff) ilvl 82+.", Array.Empty<string>(), "Armas de ataque dependem 100% do dano base local."),
                    new MetaCraftStep(2, "Magic Base", "Transmute + Augment atras de %Phys alto ou Flat Phys T1/T2.", new[] { "Orb of Transmutation", "Orb of Augmentation" }, "Base azul limpa economiza muito Exalt/Chaos."),
                    new MetaCraftStep(3, "Regal / Fracture", "Regal para Rare; se bater tri-stat ou T1 %Phys + T1 Flat, Fracturing Orb.", new[] { "Regal Orb", "Fracturing Orb" }, "Lock em %Phys facilita absurdamente o resto."),
                    new MetaCraftStep(4, "Prefixes de Dano", "Omen of Sinistral Exaltation + Greater/Perfect Exalted Orb.", new[] { "Omen of Sinistral Exaltation", "Greater Exalted Orb" }, "Fecha o trio de Prefixes locais de dano."),
                    new MetaCraftStep(5, "Suffixes (AS / +Skills / Crit)", "Omen of Dextral Exaltation + Perfect Exalted Orb; limpe lixo com Dextral Erasure.", new[] { "Omen of Dextral Exaltation", "Omen of Dextral Erasure", "Chaos Orb" }, "Protege seus Prefixes prontos ao buscar Attack Speed/Crit."),
                    new MetaCraftStep(6, "Desecration + Quality", "Preserved Jawbone no Well of Souls + Quality 20% + Artificer's Orb.", new[] { "Preserved Jawbone", "Artificer's Orb" }, "Completa o 6o mod ofensivo."),
                }),

            new MetaCraftBlueprint(
                "minion_sceptre",
                "Minion / Aura Sceptre (+Spirit)",
                "Armas",
                "Infernalist, Lich Minions, Tactician Aura",
                "Rattling / Omen Sceptre (implicit bom)",
                81,
                "% Increased Spirit, Flat Spirit, Minion Life/Damage",
                "+4/+5 Level of Minion Skills, Allies Deal/Attack Speed",
                "Spirit,Minion,Allies,Level of all",
                new[] { "Sceptres", "Sceptre" },
                new[] { "Sceptre" },
                new[]
                {
                    new MetaCraftStep(1, "Base ilvl 81+", "Base Rattling/Omen Sceptre ilvl 81+ com implicit desejado.", Array.Empty<string>(), "Libera +Level of Minion Skills maximo."),
                    new MetaCraftStep(2, "Spirit ou +Skills", "Role Magic atras de +Minion Skills ou %Spirit T1; suba com Regal Orb.", new[] { "Orb of Transmutation", "Orb of Augmentation", "Regal Orb" }, "Spirit% multiplica numero de minions/auras."),
                    new MetaCraftStep(3, "Fracture Opcional", "Com +4/+5 Minion Skills em Rare 4m, tente Fracturing Orb.", new[] { "Fracturing Orb" }, "Depois de fracturar +Skills, rollar Spirit fica trivial."),
                    new MetaCraftStep(4, "Forcar Spirit (Prefix)", "Omen of Sinistral Exaltation + Greater Exalted Orb.", new[] { "Omen of Sinistral Exaltation", "Greater Exalted Orb" }, "Busca %Spirit + Flat Spirit + Minion Damage."),
                    new MetaCraftStep(5, "Forcar Aura/Speed (Suffix)", "Omen of Dextral Exaltation + Exalted Orb.", new[] { "Omen of Dextral Exaltation", "Exalted Orb" }, "Busca Attack/Cast Speed para aliados."),
                    new MetaCraftStep(6, "Desecration + Quality", "Preserved Jawbone (Well of Souls) + Artificer's Orb.", new[] { "Preserved Jawbone", "Artificer's Orb" }, "Fecha 6 mods BIS para build de minion/aura."),
                }),

            new MetaCraftBlueprint(
                "body_armour_es",
                "Endgame ES / Hybrid Body Armour",
                "Armaduras",
                "CI / Full ES / Hybrid Casters & Rangers",
                "Vile Robe / Hexer's Robe / Falconer's Jacket",
                82,
                "T1 Flat ES, T1 %ES, Hybrid %ES/Life (ou EV/ES)",
                "Elemental Resistances, Attributes, Chaos Res / Faster Start",
                "Energy Shield,Resistance,Chaos Resistance,Life",
                new[] { "BodyArmours", "Body Armour" },
                new[] { "Robe", "Jacket", "Brigandine", "Vestment", "Plate", "Armour" },
                new[]
                {
                    new MetaCraftStep(1, "Base ilvl 82+", "Vile/Hexer's Robe ilvl 82+ (ou sua base EV/AR/ES meta).", Array.Empty<string>(), "ilvl 82+ libera T1 Flat e T1 %ES (900+ ES final)."),
                    new MetaCraftStep(2, "Prefix de Defesa", "Transmute + Augment atras de T1 %ES ou T1 Flat ES.", new[] { "Orb of Transmutation", "Orb of Augmentation" }, "Sem 2-3 Prefixes bons, nao vale gastar Omen caro."),
                    new MetaCraftStep(3, "Essence of Body / Regal", "Use Greater Essence of the Body (ou Regal) para virar Rare mantendo defesa.", new[] { "Greater Essence of the Body", "Regal Orb" }, "Fixa Life/ES enquanto sobe para Rare."),
                    new MetaCraftStep(4, "Fechar Prefixes (ES%)", "Omen of Sinistral Exaltation + Greater/Perfect Exalted Orb.", new[] { "Omen of Sinistral Exaltation", "Greater Exalted Orb" }, "Completa Flat ES + %ES + Hybrid."),
                    new MetaCraftStep(5, "Fechar Suffixes (Res/Chaos)", "Omen of Dextral Exaltation + Exalted Orb; rerole lixo com Dextral Erasure.", new[] { "Omen of Dextral Exaltation", "Omen of Dextral Erasure", "Chaos Orb" }, "Garante triple res/chaos res sem estragar o ES."),
                    new MetaCraftStep(6, "Desecration + Quality 20%", "Preserved Rib (Well of Souls) + Armourer's Scraps 20% + Artificer's Orb.", new[] { "Preserved Rib", "Artificer's Orb" }, "Maximiza ES e finaliza o 6o affix."),
                }),

            new MetaCraftBlueprint(
                "boots_35ms",
                "Endgame 35% MS Boots (ES / EV)",
                "Armaduras",
                "Universal Endgame Meta (todas as builds)",
                "Sekhema Sandals / Expert Feathered Sandals",
                82,
                "30-35% Movement Speed, T1 Flat ES/EV, %ES/EV ou Life",
                "Elemental Resistances, Chaos Res, Int/Dex/Str",
                "Movement Speed,Energy Shield,Resistance,Chaos Resistance",
                new[] { "Boots" },
                new[] { "Sandals", "Boots", "Greaves", "Sabatons" },
                new[]
                {
                    new MetaCraftStep(1, "Base ilvl 82+", "Sekhema Sandals (ES) ou base EV/AR ilvl 82+ (libera 35% MS).", Array.Empty<string>(), "35% MS exige base de endgame."),
                    new MetaCraftStep(2, "Acertar 30-35% MS", "Transmute/Augment atras de 30%+ MS + 1 mod de defesa; Regal Orb.", new[] { "Orb of Transmutation", "Orb of Augmentation", "Regal Orb" }, "Mais barato garantir MS antes de slammar defesa."),
                    new MetaCraftStep(3, "Fracture MS (opcional)", "Se cair 35% MS em Rare 4m, pode usar Fracturing Orb.", new[] { "Fracturing Orb" }, "Com 35% MS travado, vira bota mirror facilmente."),
                    new MetaCraftStep(4, "Defesa (Prefixes)", "Omen of Sinistral Exaltation + Greater Exalted Orb.", new[] { "Omen of Sinistral Exaltation", "Greater Exalted Orb" }, "Busca Flat ES/Life + %Defesa."),
                    new MetaCraftStep(5, "Resistencias (Suffixes)", "Omen of Dextral Exaltation + Exalted Orb; limpe ruim com Omen of Whittling.", new[] { "Omen of Dextral Exaltation", "Omen of Whittling", "Chaos Orb" }, "Fecha Res elemental/chaos sem perder 35% MS."),
                    new MetaCraftStep(6, "Desecration Final", "Preserved Rib (Well of Souls) + Artificer's Orb.", new[] { "Preserved Rib", "Artificer's Orb" }, "Fecha o 6o slot com mod Abyssal."),
                }),

            new MetaCraftBlueprint(
                "helmet_es_crit",
                "Endgame ES / Crit Helmet",
                "Armaduras",
                "CI Casters, Crit Bow, Minions",
                "Kamasan Tiara / Ancestral Tiara",
                82,
                "T1 Flat ES, T1 %ES, Life/Hybrid ES",
                "Crit Chance / +Minion Skills / Resistances / Attributes",
                "Energy Shield,Critical,Level of all,Resistance",
                new[] { "Helmets", "Helmet" },
                new[] { "Tiara", "Crown", "Circlet", "Helm", "Hood", "Mask" },
                new[]
                {
                    new MetaCraftStep(1, "Base ilvl 82+", "Kamasan / Ancestral Tiara ilvl 82+ (maior ES base).", Array.Empty<string>(), "Helmet da muito ES quando escalado por passive tree."),
                    new MetaCraftStep(2, "Prefix de ES ou +Skills", "Transmute/Augment atras de T1 %ES, Flat ES ou +Skills; Regal.", new[] { "Orb of Transmutation", "Orb of Augmentation", "Regal Orb" }, "Define o nucleo do item antes de Exalts."),
                    new MetaCraftStep(3, "Completar Prefixes", "Omen of Sinistral Exaltation + Greater/Perfect Exalted Orb.", new[] { "Omen of Sinistral Exaltation", "Greater Exalted Orb" }, "Empilha 3 Prefixes defensivos fortes."),
                    new MetaCraftStep(4, "Crit / Res (Suffixes)", "Omen of Dextral Exaltation + Exalted Orb.", new[] { "Omen of Dextral Exaltation", "Exalted Orb" }, "Fecha Crit Chance / Res / Atributo."),
                    new MetaCraftStep(5, "Limpeza Segura", "Omen of Whittling + Chaos Orb no pior tier.", new[] { "Omen of Whittling", "Chaos Orb" }, "Remove o mod mais baixo preservando T1 ES."),
                    new MetaCraftStep(6, "Desecration + Quality", "Preserved Rib (Well of Souls) + 20% Quality + Artificer's Orb.", new[] { "Preserved Rib", "Artificer's Orb" }, "Completa 6 mods BIS."),
                }),

            new MetaCraftBlueprint(
                "amulet_plus3",
                "+3/+4 Skill & Spirit Amulet",
                "Acessorios",
                "Universal BIS Meta (todas as builds endgame)",
                "Solar Amulet (+Spirit) / Stellar Amulet (+All Attr)",
                75,
                "+Spirit, Max ES / %ES, Max Life, Cast/Spell%",
                "+3 Level of all Spell/Melee/Proj Skills, Crit Bonus, All Res",
                "Level of all,Spirit,Energy Shield,Critical",
                new[] { "Amulets", "Amulet" },
                new[] { "Amulet", "Solar", "Stellar", "Lunar" },
                new[]
                {
                    new MetaCraftStep(1, "Base ilvl 75+", "Solar Amulet (Spirit) ou Lunar/Stellar ilvl 75+ (+3 Skills).", Array.Empty<string>(), "Solar Amulet adiciona Spirit implicito valiosissimo."),
                    new MetaCraftStep(2, "Fracturar +3 Skills", "Role ou compre base com +3 Skills ja FRACTURADO (pula RNG 1/4).", new[] { "Fracturing Orb" }, "Travando +3 Skills voce pode limpar tudo sem medo."),
                    new MetaCraftStep(3, "Essence / Annul Limpo", "Aplique Essence da build; limpe mods lixo com Annul / Chaos direcional.", new[] { "Orb of Annulment", "Chaos Orb" }, "Mantem +3 Skills intacto enquanto abre slots."),
                    new MetaCraftStep(4, "Catalysts + Catalysing Exalt", "Aplique 20% Catalyst + Omen of Catalysing Exaltation + Perfect Exalted Orb.", new[] { "Omen of Catalysing Exaltation", "Perfect Exalted Orb" }, "Aumenta muito a chance de rolar atributos/caster/defense T1."),
                    new MetaCraftStep(5, "Direcional Final", "Feche o lado aberto com Omen of Dextral/Sinistral Exaltation.", new[] { "Omen of Dextral Exaltation", "Omen of Sinistral Exaltation", "Exalted Orb" }, "Evita brickar o ultimo slot."),
                    new MetaCraftStep(6, "Desecration (Collarbone)", "Preserved Collarbone (Well of Souls) + Omen of Light se precisar tentar de novo.", new[] { "Preserved Collarbone", "Omen of Light" }, "Entrega o 6o mod Abyssal BIS em amuleto."),
                }),

            new MetaCraftBlueprint(
                "ring_breach_dps",
                "DPS / Breach / Attribute Ring",
                "Acessorios",
                "Crit Attack, Howa/Stat Stackers, Casters",
                "Breach Ring (40% max quality) / Prismatic Ring",
                82,
                "Flat Attack Damage / Flat Life / ES / Mana",
                "All Attributes / Int / Dex / Str / Cast/Attack Speed / Res",
                "Attributes,All Elemental,Resistance,Life,Energy Shield,Attack",
                new[] { "Rings", "Ring" },
                new[] { "Ring", "Breach", "Prismatic", "Sapphire", "Amethyst" },
                new[]
                {
                    new MetaCraftStep(1, "Base ilvl 82+", "Breach Ring (aceita ate 40% Catalyst quality!) ou Prismatic ilvl 82+.", Array.Empty<string>(), "40% Catalyst dobra o ganho de Attributes ou Ele Damage."),
                    new MetaCraftStep(2, "Magic Base / Essence", "Transmute/Augment ou Greater Essence (Flat Damage/Life/Mana).", new[] { "Orb of Transmutation", "Orb of Augmentation", "Regal Orb" }, "Garante 1-2 mods principais antes dos Exalts."),
                    new MetaCraftStep(3, "Catalysts + Omen", "Encha de Catalyst da tag desejada + Omen of Catalysing Exaltation + Exalt.", new[] { "Omen of Catalysing Exaltation", "Greater Exalted Orb" }, "Puxa fortissimo o peso dos mods de Attribute/Attack/Life."),
                    new MetaCraftStep(4, "Prefixes / Suffixes", "Sinistral Exalt (Flat/Life/ES) e Dextral Exalt (Res/Attributes/Speed).", new[] { "Omen of Sinistral Exaltation", "Omen of Dextral Exaltation", "Exalted Orb" }, "Controla equilibrio entre dano e resistencia."),
                    new MetaCraftStep(5, "Limpeza com Whittling", "Omen of Whittling + Chaos para trocar o pior affix.", new[] { "Omen of Whittling", "Chaos Orb" }, "Sobe tiers sem estragar os god rolls."),
                    new MetaCraftStep(6, "Desecration Final", "Preserved Collarbone no Well of Souls + repor Catalyst 40% se precisar.", new[] { "Preserved Collarbone" }, "Completa 6 mods + quality maxima."),
                }),

            new MetaCraftBlueprint(
                "quiver_focus",
                "Crit/Proj Quiver & Spell Focus",
                "Offhand",
                "Deadeye Bow / Stormweaver / Lich",
                "Primed / Visceral Quiver | Tasalian Focus",
                81,
                "Quiver: Bow Damage, Flat Phys/Cold, Life | Focus: Flat ES, %ES, %Spell",
                "Quiver: +Proj Skills, Crit, Attack Speed | Focus: Cast Speed, Crit, Res",
                "Projectile,Critical,Attack Speed,Energy Shield,Spell Damage,Cast Speed",
                new[] { "Quiver", "Focus" },
                new[] { "Quiver", "Focus" },
                new[]
                {
                    new MetaCraftStep(1, "Base ilvl 81+", "Visceral/Primed Quiver ou Tasalian Focus ilvl 81+.", Array.Empty<string>(), "Libera +2 Projectile Skills no quiver e ES maximo no focus."),
                    new MetaCraftStep(2, "Base Magic Forte", "Transmute/Augment atras de +Proj Skills/Bow Dmg (quiver) ou %ES/Flat ES (focus).", new[] { "Orb of Transmutation", "Orb of Augmentation", "Regal Orb" }, "Offhand e muito barato de filtrar azul."),
                    new MetaCraftStep(3, "Homogenising / Sinistral", "Use Omen of Sinistral Exaltation para fechar Prefixes de dano/ES.", new[] { "Omen of Sinistral Exaltation", "Greater Exalted Orb" }, "Empilha 3 Prefixes fortes sem poluir Suffixes."),
                    new MetaCraftStep(4, "Dextral (Crit/Speed)", "Use Omen of Dextral Exaltation + Exalted/Perfect Exalt.", new[] { "Omen of Dextral Exaltation", "Perfect Exalted Orb" }, "Puxa Speed e Crit Chance/Bonus."),
                    new MetaCraftStep(5, "Polimento", "Omen of Whittling + Chaos para tirar o pior mod.", new[] { "Omen of Whittling", "Chaos Orb" }, "Segura os mods T1/T2."),
                    new MetaCraftStep(6, "Desecration", "Quiver usa Preserved Jawbone; Focus usa Preserved Rib no Well of Souls.", new[] { "Preserved Jawbone", "Preserved Rib" }, "Fecha 6 mods com bonus Abyssal."),
                }),
        };

        public static bool TryGetLivePriceEx(string currencyName, out double priceEx)
        {
            priceEx = 0;
            if (string.IsNullOrWhiteSpace(currencyName)) return false;
            var (divChaos, exChaos) = PoeNinjaPriceFetcher.GetCurrencyRates();
            if (exChaos <= 0) return false;
            if (string.Equals(currencyName, "Exalted Orb", StringComparison.OrdinalIgnoreCase))
            {
                priceEx = 1.0;
                return true;
            }

            if (string.Equals(currencyName, "Divine Orb", StringComparison.OrdinalIgnoreCase) && divChaos > 0)
            {
                priceEx = divChaos / exChaos;
                return true;
            }

            var p = PoeNinjaPriceFetcher.GetPrice(currencyName);
            if (p != null && p.PriceChaos > 0)
            {
                priceEx = p.PriceChaos / exChaos;
                return true;
            }

            return false;
        }

        public static string FormatLiveEx(double ex)
        {
            if (ex <= 0) return "-";
            var (divChaos, exChaos) = PoeNinjaPriceFetcher.GetCurrencyRates();
            var divInEx = exChaos > 0 && divChaos > 0 ? divChaos / exChaos : 80.0;
            if (ex >= divInEx && divInEx > 1.0)
            {
                return $"{ex / divInEx:0.##} div ({ex:0} ex)";
            }

            return ex >= 10 ? $"{ex:0.#} ex" : $"{ex:0.##} ex";
        }

        public static MetaCraftBlueprint? MatchBlueprint(Item? item)
        {
            if (item == null) return null;
            var path = item.Path ?? string.Empty;
            var baseName = item.TryGetComponent<Base>(out var b) && b != null ? b.BaseItemName ?? string.Empty : string.Empty;

            foreach (var bp in Blueprints)
            {
                foreach (var kw in bp.PathKeywords)
                {
                    if (path.Contains(kw, StringComparison.OrdinalIgnoreCase))
                    {
                        return bp;
                    }
                }
            }

            foreach (var bp in Blueprints)
            {
                foreach (var kw in bp.BaseKeywords)
                {
                    if (baseName.Contains(kw, StringComparison.OrdinalIgnoreCase))
                    {
                        return bp;
                    }
                }
            }

            return null;
        }

        public static (int StepNumber, string LiveHint, bool IlvlWarning) EstimateCurrentStep(MetaCraftBlueprint bp, Item item)
        {
            var hasBase = item.TryGetComponent<Base>(out var b);
            var hasMods = item.TryGetComponent<Mods>(out var mods);
            if (!hasMods || mods == null)
            {
                return (1, "Sem componente Mods visivel.", false);
            }

            var ilvlWarning = mods.ItemLevel > 0 && mods.ItemLevel < bp.MinIlvl;
            if (hasBase && b != null && b.IsCorrupted)
            {
                return (bp.Steps.Length, "CORRUPTED: item travado para craft.", ilvlWarning);
            }

            if (mods.IsMirrored)
            {
                return (bp.Steps.Length, "MIRRORED: item travado para craft.", ilvlWarning);
            }

            if (!mods.IsIdentified && mods.Rarity != Rarity.Normal)
            {
                return (1, "Nao identificado: use Scroll of Wisdom / Doryani.", ilvlWarning);
            }

            var count = mods.ExplicitMods.Count;
            if (mods.Rarity == Rarity.Normal)
            {
                return (2, "Normal: use Transmute/Augment (ou Essence) para fundar o item.", ilvlWarning);
            }

            if (mods.Rarity == Rarity.Magic)
            {
                return count < 2
                    ? (2, "Magic (1m): use Augment atras do 2o mod T1/T2.", ilvlWarning)
                    : (3, "Magic (2m): use Regal (preserva mods) ou Alchemy (rerola 4m novos).", ilvlWarning);
            }

            if (mods.Rarity == Rarity.Rare)
            {
                if (count < 4)
                {
                    return (3, $"Rare ({count}m): complete 4 mods; considere Fracture se tiver mod T1 raro.", ilvlWarning);
                }

                if (count == 4)
                {
                    return (4, "Rare (4m): use Omen of Sinistral/Dextral Exaltation ou Fracturing Orb.", ilvlWarning);
                }

                if (count == 5)
                {
                    return (5, "Rare (5m): feche o 6o mod com Omen + Exalt ou Preserved Bone (Desecration).", ilvlWarning);
                }

                return (6, "Rare (6m): limpe mod fraco com Omen of Whittling + Chaos, ou finalize Quality/Sockets/Divine.", ilvlWarning);
            }

            return (1, "Item Unico: verifique roll e Alt+D.", ilvlWarning);
        }

        public void DrawMatchedBlueprintSummary(Item? item, Action<string> onApplyTargetPatterns)
        {
            var bp = MatchBlueprint(item);
            if (item == null || bp == null)
            {
                ImGui.TextDisabled("Blueprint Meta: passe o mouse em arma/armadura/joia e aperte Alt+C.");
                return;
            }

            var (stepNum, hint, ilvlWarn) = EstimateCurrentStep(bp, item);
            ImGui.Separator();
            ImGui.TextColored(new Vector4(0.35f, 1f, 0.72f, 1f), $"Meta Blueprint: {bp.Title} (ilvl {bp.MinIlvl}+)");
            if (ilvlWarn && item.TryGetComponent<Mods>(out var m))
            {
                ImGui.TextColored(new Vector4(1f, 0.35f, 0.35f, 1f), $"ATENCAO: ilvl {m.ItemLevel} < {bp.MinIlvl} (pode nao rolar T1 maximo!)");
            }

            ImGui.TextColored(new Vector4(1f, 0.85f, 0.35f, 1f), $"Passo atual #{stepNum}/{bp.Steps.Length}: {hint}");
            ImGui.TextDisabled($"Prefixes: {bp.TargetPrefixes}");
            ImGui.TextDisabled($"Suffixes: {bp.TargetSuffixes}");
            if (ImGui.SmallButton($"Carregar Alvos no Auto-Roll##BpApply_{bp.Id}"))
            {
                onApplyTargetPatterns(bp.AutoRollPatternsCsv);
                this.statusToast = $"Alvos carregados: {bp.AutoRollPatternsCsv}";
                this.statusToastUntilMs = Environment.TickCount64 + 3000;
            }

            if (this.statusToastUntilMs > Environment.TickCount64 && !string.IsNullOrEmpty(this.statusToast))
            {
                ImGui.SameLine();
                ImGui.TextColored(new Vector4(0.35f, 1f, 0.45f, 1f), this.statusToast);
            }
        }

        public void DrawBlueprintsTab(Action<string> onApplyTargetPatterns)
        {
            ImGui.SetNextItemWidth(120f);
            ImGui.Combo("Slot##BpCat", ref this.bpCatIndex, BlueprintCategories, BlueprintCategories.Length);
            ImGui.SameLine();
            ImGui.SetNextItemWidth(200f);
            ImGui.InputTextWithHint("##BpSearch", "Buscar (bow, wand, es, amulet...)", ref this.bpSearch, 64);

            if (this.statusToastUntilMs > Environment.TickCount64 && !string.IsNullOrEmpty(this.statusToast))
            {
                ImGui.TextColored(new Vector4(0.35f, 1f, 0.45f, 1f), this.statusToast);
            }

            var selectedCat = BlueprintCategories[this.bpCatIndex];
            ImGui.BeginChild("MetaBpScroll", new Vector2(0f, 390f), ImGuiChildFlags.Borders);
            foreach (var bp in Blueprints)
            {
                if (!string.Equals(selectedCat, "Todos", StringComparison.Ordinal) &&
                    !string.Equals(bp.SlotCategory, selectedCat, StringComparison.Ordinal))
                {
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(this.bpSearch) &&
                    !bp.Title.Contains(this.bpSearch, StringComparison.OrdinalIgnoreCase) &&
                    !bp.MetaBuilds.Contains(this.bpSearch, StringComparison.OrdinalIgnoreCase) &&
                    !bp.RecommendedBases.Contains(this.bpSearch, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var estTotalEx = EstimateBlueprintTotalEx(bp);
                var costTag = estTotalEx > 0 ? $" | ~{FormatLiveEx(estTotalEx)}" : string.Empty;
                if (ImGui.CollapsingHeader($"{bp.Title} [ilvl {bp.MinIlvl}+]{costTag}###bp_{bp.Id}"))
                {
                    ImGui.TextColored(new Vector4(0.45f, 0.9f, 1f, 1f), $"Meta (poe.ninja): {bp.MetaBuilds}");
                    ImGui.TextDisabled($"Bases: {bp.RecommendedBases}");
                    ImGui.TextDisabled($"Prefixes: {bp.TargetPrefixes}");
                    ImGui.TextDisabled($"Suffixes: {bp.TargetSuffixes}");
                    if (ImGui.SmallButton($"Usar Alvos no Auto-Roll##TabApply_{bp.Id}"))
                    {
                        onApplyTargetPatterns(bp.AutoRollPatternsCsv);
                        this.statusToast = $"Alvos de '{bp.Title}' carregados!";
                        this.statusToastUntilMs = Environment.TickCount64 + 3500;
                    }

                    ImGui.Separator();
                    foreach (var step in bp.Steps)
                    {
                        ImGui.TextColored(new Vector4(1f, 0.85f, 0.35f, 1f), $"Passo {step.Number}: {step.Title}");
                        ImGui.TextWrapped(step.Instruction);
                        if (step.CurrenciesUsed.Length > 0)
                        {
                            var parts = new List<string>(step.CurrenciesUsed.Length);
                            foreach (var cur in step.CurrenciesUsed)
                            {
                                parts.Add(TryGetLivePriceEx(cur, out var pEx) ? $"{cur} ({FormatLiveEx(pEx)})" : cur);
                            }

                            ImGui.TextColored(new Vector4(0.35f, 1f, 0.55f, 1f), $"Custo vivo: {string.Join(" | ", parts)}");
                        }

                        ImGui.TextDisabled($"Por que: {step.Why}");
                        ImGui.Spacing();
                    }
                }
            }

            ImGui.EndChild();
        }

        public void DrawOrbEncyclopediaTab()
        {
            ImGui.SetNextItemWidth(135f);
            ImGui.Combo("Tipo##OrbCat", ref this.orbCatIndex, OrbCategories, OrbCategories.Length);
            ImGui.SameLine();
            ImGui.SetNextItemWidth(210f);
            ImGui.InputTextWithHint("##OrbSearch", "Buscar (exalt, omen, whittling...)", ref this.orbSearch, 64);
            ImGui.TextDisabled("Fonte: PoE2DB (1.0). NAO existe Orb of Scouring nem Alteration no PoE2.");

            var selectedCat = OrbCategories[this.orbCatIndex];
            if (ImGui.BeginTable("MetaOrbTable", 4, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable, new Vector2(0f, 380f)))
            {
                ImGui.TableSetupColumn("Orb / Omen", ImGuiTableColumnFlags.WidthFixed, 175f);
                ImGui.TableSetupColumn("Alvo", ImGuiTableColumnFlags.WidthFixed, 95f);
                ImGui.TableSetupColumn("Efeito (PoE2DB) & Dica Pro", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableSetupColumn("Preco", ImGuiTableColumnFlags.WidthFixed, 95f);
                ImGui.TableHeadersRow();

                foreach (var orb in OrbCatalog)
                {
                    if (!string.Equals(selectedCat, "Todos", StringComparison.Ordinal) &&
                        !string.Equals(orb.Category, selectedCat, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (!string.IsNullOrWhiteSpace(this.orbSearch) &&
                        !orb.Name.Contains(this.orbSearch, StringComparison.OrdinalIgnoreCase) &&
                        !orb.Effect.Contains(this.orbSearch, StringComparison.OrdinalIgnoreCase) &&
                        !orb.ProTip.Contains(this.orbSearch, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    ImGui.TableNextRow();
                    ImGui.TableSetColumnIndex(0);
                    var col = orb.Category switch
                    {
                        "Omens" => new Vector4(0.85f, 0.55f, 1f, 1f),
                        "Essences/Abyss" => new Vector4(0.35f, 1f, 0.72f, 1f),
                        _ => new Vector4(1f, 0.85f, 0.35f, 1f),
                    };
                    ImGui.TextColored(col, orb.Name);

                    ImGui.TableSetColumnIndex(1);
                    ImGui.TextDisabled(orb.ValidTarget);

                    ImGui.TableSetColumnIndex(2);
                    ImGui.TextWrapped(orb.Effect);
                    ImGui.TextDisabled(orb.ProTip);

                    ImGui.TableSetColumnIndex(3);
                    if (TryGetLivePriceEx(orb.PriceLookupKey, out var pEx))
                    {
                        ImGui.TextColored(new Vector4(0.35f, 1f, 0.45f, 1f), FormatLiveEx(pEx));
                    }
                    else
                    {
                        ImGui.TextDisabled("-");
                    }
                }

                ImGui.EndTable();
            }
        }

        private static double EstimateBlueprintTotalEx(MetaCraftBlueprint bp)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var total = 0.0;
            foreach (var step in bp.Steps)
            {
                foreach (var cur in step.CurrenciesUsed)
                {
                    if (!seen.Add(cur)) continue;
                    if (TryGetLivePriceEx(cur, out var pEx))
                    {
                        total += pEx;
                    }
                }
            }

            return total;
        }
    }
}
