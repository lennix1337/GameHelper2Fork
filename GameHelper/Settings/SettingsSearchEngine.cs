// <copyright file="SettingsSearchEngine.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace GameHelper.Settings
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Numerics;
    using System.Reflection;
    using System.Text;
    using ClickableTransparentOverlay.Win32;
    using Coroutine;
    using CoroutineEvents;
    using GameHelper.Plugin;
    using GameHelper.Ui;
    using GameHelper.Utils;
    using ImGuiNET;
    using Newtonsoft.Json;

    internal enum SearchFilter
    {
        All = 0,
        Automations = 1,
        Combat = 2,
        Loot = 3,
        EnabledOnly = 4,
        DisabledOnly = 5,
    }

    internal static class SettingsSearchEngine
    {
        private sealed record SettingMeta(
            string DisplayName,
            string Description,
            string Category,
            string Aliases,
            bool IsAutomation,
            string? HotkeyHint = null);

        private sealed class IndexedSetting
        {
            public required string OwnerName { get; init; }
            public required string PageId { get; init; }
            public required object Target { get; init; }
            public required FieldInfo Field { get; init; }
            public required string DisplayName { get; init; }
            public required string Description { get; init; }
            public required string Category { get; init; }
            public required bool IsAutomation { get; init; }
            public string? HotkeyHint { get; init; }
            public required string SearchHaystack { get; init; }
        }

        private static readonly VK[] CommonVirtualKeys =
        {
            VK.F1, VK.F2, VK.F3, VK.F4, VK.F5, VK.F6, VK.F7, VK.F8, VK.F9, VK.F10, VK.F11, VK.F12,
            VK.INSERT, VK.HOME, VK.END, VK.DELETE, VK.PRIOR, VK.NEXT,
            VK.SPACE, VK.SHIFT, VK.CONTROL, VK.MENU,
            VK.KEY_Q, VK.KEY_W, VK.KEY_E, VK.KEY_R, VK.KEY_T, VK.KEY_F,
            VK.KEY_1, VK.KEY_2, VK.KEY_3, VK.KEY_4, VK.KEY_5,
        };

        private static readonly string[] AllAutomationFieldNames =
        {
            "AutoSteerDodge",
            "AutoBurstSync",
            "EnableBulkRoller",
            "EnableAutoVendor",
            "EnableAutoCraft",
            "EnableAngeAutoTrader",
            "EnableAutoPlaceExplosives",
        };

        private static readonly Dictionary<string, SettingMeta> CuratedMeta = new(StringComparer.Ordinal)
        {
            ["AutoSteerDodge"] = new(
                "Auto-Steer Dodge",
                "Move o mouse para o SafeSpot e aperta Dodge sozinho em ameacas letais.",
                "Combate",
                "ultra instinct dodge desviar rolar space auto esquiva",
                true,
                "Space"),
            ["AutoBurstSync"] = new(
                "Auto Burst Sync",
                "Aperta a tecla Burst/Warcry quando um Boss leva Stun, Freeze, Electrocute ou Armour Break.",
                "Combate",
                "ultra instinct burst warcry stun freeze break combo r",
                true,
                "R"),
            ["UltraInstinctDodgeOnUniqueBoss"] = new(
                "Desviar de Boss Unico",
                "Permite o Auto-Steer Dodge reagir a slams/cones letais de bosses unicos.",
                "Combate",
                "boss slam cone unico auto dodge",
                true),
            ["UltraInstinctDodgeOnOneShotVolatile"] = new(
                "Desviar de Volatile / One-Shot",
                "Permite o Auto-Steer Dodge reagir a bombas com timer real de explosao.",
                "Combate",
                "volatile bomba explosion one shot on death",
                true),
            ["UltraInstinctDodgeOnLethalGround"] = new(
                "Desviar de Ground Letal",
                "Reage a pocas Blood/Boss/Void/Lava (nunca Shock/Chill/Burning).",
                "Combate",
                "ground chao blood boss void lava poca",
                true),
            ["UltraInstinctMinCastSec"] = new(
                "Cast minimo Boss (s)",
                "Tempo minimo de cast antes de acionar dodge em boss.",
                "Combate",
                "cast delay tempo boss dodge",
                false),
            ["UltraInstinctMaxFuseSec"] = new(
                "Fuse max Volatile (s)",
                "Tempo restante maximo no timer da bomba para acionar dodge.",
                "Combate",
                "fuse timer volatile bomba dodge",
                false),
            ["UltraInstinctTriggerRadius"] = new(
                "Raio gatilho Dodge (grid)",
                "Distancia em unidades de grid para considerar uma ameaca proxima.",
                "Combate",
                "raio radius distancia gatilho trigger dodge",
                false),
            ["UltraInstinctOnlyWhenHpBelowPct"] = new(
                "So desviar se HP <= %",
                "Limite de vida para ativar dodge automatico (100 = sempre em ameaca letal).",
                "Combate",
                "hp vida limite gate dodge",
                false),
            ["UltraInstinctDodgeCooldownMs"] = new(
                "Cooldown Auto-Dodge (ms)",
                "Intervalo minimo entre dois dodges automaticos.",
                "Combate",
                "cooldown cd delay ms dodge",
                false),
            ["UltraInstinctBurstCooldownMs"] = new(
                "Cooldown Auto-Burst (ms)",
                "Intervalo minimo entre duas execucoes do Burst Sync.",
                "Combate",
                "cooldown cd delay ms burst",
                false),
            ["UltraInstinctDodgeVk"] = new(
                "Tecla Dodge (VK)",
                "Codigo virtual da tecla de Dodge Roll enviada pelo Auto-Steer Dodge.",
                "Combate",
                "tecla keybind space shift dodge",
                false),
            ["UltraInstinctBurstVk"] = new(
                "Tecla Burst (VK)",
                "Codigo virtual da tecla de Burst/Warcry enviada pelo Auto Burst Sync.",
                "Combate",
                "tecla keybind r burst warcry",
                false),
            ["EnableDodgePredictor"] = new(
                "Predictor de Ameacas & Dodge",
                "Chave geral dos alertas, hitboxes e telegraphs visuais do WorldDrawing.",
                "Combate",
                "worlddrawing alerta visual telegraph hazard",
                false),
            ["ShowVolatileTimers"] = new(
                "Timers de Volatile / Bombas",
                "Mostra circulos de explosao com contagem regressiva real (DiesAfterTime).",
                "Combate",
                "volatile boom timer bomba on death",
                false),
            ["ShowThreatTelegraphs"] = new(
                "Telegraphs de Boss / Rare",
                "Desenha cones de ataque e avisos visuais de Rares e Bosses.",
                "Combate",
                "telegraph cone boss rare ataque",
                false),
            ["ShowBossAimTelegraphs"] = new(
                "Mira exata do Boss (CurrentAction)",
                "Mostra linha e circulo de impacto do alvo atual do Boss/Rare.",
                "Combate",
                "aim mira target currentaction boss",
                false),
            ["ShowProjectileTrajectories"] = new(
                "Trajetoria de Projeteis (CPA)",
                "Projeta linha e ponto de colisao mais proximo para projeteis inimigos.",
                "Combate",
                "projetil projectile seta flecha ray cpa",
                false),
            ["ShowSafeSpotSuggestion"] = new(
                "Seta SafeSpot (ROLE AQUI)",
                "Calcula e aponta o local caminhavel mais seguro fora dos perigos.",
                "Combate",
                "safespot role aqui seta verde seguro dodge",
                false),
            ["ShowGroundEffectHitboxes"] = new(
                "Hitboxes de GroundEffect",
                "Desenha o raio nativo exato das pocas no chao.",
                "Combate",
                "ground chao hitbox poca area",
                false),
            ["GroundShowBloodAndBoss"] = new(
                "Ground: Blood / Boss / Void / Lava",
                "Exibe pocas letais de sangue, boss, void e lava.",
                "Combate",
                "ground blood boss void lava",
                false),
            ["GroundShowChaosAndCaustic"] = new(
                "Ground: Chaos / Caustic / Desecrated",
                "Exibe pocas de dano continuo de caos, veneno e desecrated.",
                "Combate",
                "ground chaos caustic poison desecrated",
                false),
            ["GroundShowBurningIgnited"] = new(
                "Ground: Ignited / Burning",
                "Exibe chao incendiado/burning (desligado por padrao para limpar a tela).",
                "Combate",
                "ground fire burning ignited fogo",
                false),
            ["GroundShowUtilityShockChill"] = new(
                "Ground: Shocked / Chilled / Tar",
                "Exibe superficies utilitarias sem dano direto (nunca geram alerta letal).",
                "Combate",
                "ground shock chill tar gelo raio utilidade",
                false),
            ["ShowPostDeathLootShield"] = new(
                "Escudo de Loot Pos-Morte",
                "Marca loot e corpos sob perigos ativos com aviso ESPERA.",
                "Combate",
                "loot shield pos morte espera perigo",
                false),
            ["ShowCombatHud"] = new(
                "HUD Tatico de Combate",
                "Mostra DPS em tempo real, uptime de Guard e TTK de Boss.",
                "Combate",
                "hud dps guard ttk boss combate",
                false),
            ["ShowRareModTags"] = new(
                "Tags de Mods em Rares",
                "Exibe pills compactas sobre monstros Raros (ex: VOLATILE).",
                "Combate",
                "rare mod tag pill overhead",
                false),
            ["ShowComboWeakAura"] = new(
                "Combo WeakAura",
                "Pill contextual abaixo do personagem (BURST WINDOW, EXECUTE, GUARD).",
                "Combate",
                "weakaura combo pill burst execute guard",
                false),
            ["EnableCombatHitLab"] = new(
                "Hit-Lab Replay 60Hz",
                "Grava buffer de 300 frames de HP/ES/Boss para revisar mortes.",
                "Combate",
                "hit lab replay morte death f10",
                false,
                "F10"),
            ["EnableConquerorsGuard"] = new(
                "Conquerors War-Table HUD",
                "Mostra media movel de Army Power (5 batalhas) e timers de Commanders.",
                "Combate",
                "conquerors war table army power siege",
                false),
            ["ShowBulkAutomationPanel"] = new(
                "Painel Flutuante Bulk Tools",
                "Exibe a janela flutuante com Auto-Vendor e Bulk Roller ao abrir Stash/Inv.",
                "Loot",
                "bulk tools painel janela flutuante stash inventario",
                false),
            ["EnableBulkRoller"] = new(
                "Bulk Waystone / Tablet Roller",
                "Rola Waystones/Tablets em lote (Wisdom, Alch, Exalt, Chaos, Vaal).",
                "Loot",
                "bulk roller mapas waystone tablet alch exalt vaal f3",
                true,
                "F3"),
            ["EnableAutoVendor"] = new(
                "Auto-Vendor / Disenchant Lixo",
                "Move/vende itens lixo protegendo itens valiosos, Quality e 2 colunas.",
                "Loot",
                "vendor disenchant lixo vender auto f6",
                true,
                "F6"),
            ["EnableAutoCraft"] = new(
                "Auto-Craft 60Hz",
                "Aplica orbs automaticamente no item travado dentro do Craft Coach.",
                "Loot",
                "auto craft roll orb shift f8 coach",
                true,
                "F8"),
            ["EnableAngeAutoTrader"] = new(
                "Ange Auto-Trader / Market Maker",
                "Executa fila de ordens e market maker no Currency Exchange da Ange.",
                "Loot",
                "ange alva auto trader market maker arbitrage f9",
                true,
                "F9"),
            ["EnableVoiceCallouts"] = new(
                "Voice Callouts (Windows TTS)",
                "Fala alertas importantes em voz alta usando sintetizador do Windows.",
                "Loot",
                "voice tts voz audio callout fala",
                false,
                "TTS"),
            ["BulkMinWaystoneTier"] = new(
                "Bulk Roller: Tier minimo",
                "Tier minimo de Waystone incluido no lote automatico.",
                "Loot",
                "bulk waystone tier mapa 15",
                false),
            ["BulkMinWaystoneMods"] = new(
                "Bulk Roller: Mods minimos",
                "Quantidade minima de mods explicitos antes de parar.",
                "Loot",
                "bulk waystone mods quantidade 4 6",
                false),
            ["BulkVaalT15ToT16"] = new(
                "Bulk Roller: Vaal T15 -> T16",
                "Aplica Vaal Orb em Waystones T15 prontos para tentar T16.",
                "Loot",
                "bulk vaal t15 t16 corrupt",
                false),
            ["BulkIncludeTablets"] = new(
                "Bulk Roller: Incluir Tablets",
                "Inclui Tablets no lote de roll automatico.",
                "Loot",
                "bulk tablet incluir",
                false),
            ["BulkRerollDangerousMods"] = new(
                "Bulk Roller: Rerolar Perigosos",
                "Usa Alch (Magic) ou Chaos (Rare) quando detectar mod perigoso.",
                "Loot",
                "bulk dangerous perigoso reroll chaos alch",
                false),
            ["BulkRollerHotKey"] = new(
                "Hotkey Bulk Roller",
                "Tecla para iniciar/parar o Bulk Roller (nunca use F5 /hideout).",
                "Loot",
                "hotkey tecla bulk roller f3",
                false),
            ["VendorHotKey"] = new(
                "Hotkey Auto-Vendor",
                "Tecla para iniciar/parar o Auto-Vendor Lixo (nunca use F5 /hideout).",
                "Loot",
                "hotkey tecla vendor f6",
                false),
            ["VendorProtectMinValueEx"] = new(
                "Auto-Vendor: Proteger >= ex",
                "Nunca vende itens avaliados neste valor em Exalted ou acima.",
                "Loot",
                "vendor proteger valor ex exalted",
                false),
            ["VendorProtectFirst2Columns"] = new(
                "Auto-Vendor: Proteger 2 colunas",
                "Ignora automaticamente as duas primeiras colunas do inventario.",
                "Loot",
                "vendor proteger colunas inventario",
                false),
            ["EnableCraftCoach"] = new(
                "Craft Coach + Roll-Stopper",
                "Abre guia ao vivo de craft e meta blueprints (Alt+C no item).",
                "Loot",
                "craft coach blueprint poe2db alt+c",
                false,
                "Alt+C"),
            ["ShowAlvaArbitrage"] = new(
                "Scanner Arbitragem Ange",
                "Abre scanner de spread e oportunidades no Currency Exchange.",
                "Loot",
                "ange alva arbitrage spread currency exchange",
                false),
            ["EnableAutoPlaceExplosives"] = new(
                "Expedition Auto-Place Explosives",
                "Posiciona explosivos da Expedition automaticamente usando curvas Bezier.",
                "Map & Mechanics",
                "expedition explosivo auto place f4 bezier",
                true,
                "F4"),
            ["ReadOnlyMode"] = new(
                "Modo Seguro (ReadOnlyMode)",
                "Kill-switch global: bloqueia TODO input simulado (mouse/teclado) e disconnects.",
                "Core",
                "readonly modo seguro kill switch bloquear input seguranca",
                false),
            ["ZenModeAutoDeclutter"] = new(
                "Zen Mode (Limpar Loot em Combate)",
                "Esconde labels de loot de baixo valor durante combate pesado.",
                "Core",
                "zen mode clutter esconder loot combate",
                false),
            ["HideOverlayFromCapture"] = new(
                "Esconder Overlay de Captura",
                "Oculta janelas do overlay em OBS, Discord e capturas de tela.",
                "Core",
                "obs discord captura stream esconder capture",
                false),
            ["MainMenuHotKey"] = new(
                "Tecla do Menu Principal",
                "Tecla para abrir e fechar a janela de configuracoes.",
                "Core",
                "hotkey f12 menu abrir fechar",
                false,
                "F12"),
        };

        private static List<IndexedSetting> cachedIndex = new();
        private static string cachedSignature = string.Empty;

        internal static int CountMatches(
            IReadOnlyCollection<PluginContainer> enabledPlugins,
            string query,
            SearchFilter filter)
        {
            var index = GetOrBuildIndex(enabledPlugins);
            var tokens = TokenizeQuery(query);
            var count = 0;
            for (var i = 0; i < index.Count; i++)
            {
                if (Matches(index[i], tokens, filter))
                {
                    count++;
                }
            }

            return count;
        }

        internal static void DrawSearchResults(
            IReadOnlyCollection<PluginContainer> enabledPlugins,
            string query,
            SearchFilter filter,
            Action<string> onNavigateToPage)
        {
            var index = GetOrBuildIndex(enabledPlugins);
            var tokens = TokenizeQuery(query);
            var matched = new List<IndexedSetting>();
            foreach (var item in index)
            {
                if (Matches(item, tokens, filter))
                {
                    matched.Add(item);
                }
            }

            if (matched.Count == 0)
            {
                ImGuiTheme.BeginCard("search_empty", "Nenhum resultado encontrado", "0", ImGuiTheme.Warning);
                ImGui.PushStyleColor(ImGuiCol.Text, ImGuiTheme.TextMuted);
                ImGui.TextWrapped("Tente outro termo (ex: dodge, burst, vendor, roller, ground, f3, obs) ou troque o filtro acima.");
                ImGui.PopStyleColor();
                ImGuiTheme.EndCard();
                return;
            }

            var groups = matched
                .GroupBy(x => (x.OwnerName, x.PageId))
                .OrderBy(g => g.Key.OwnerName == "Core" ? 0 : 1)
                .ThenBy(g => g.Key.OwnerName, StringComparer.OrdinalIgnoreCase);

            foreach (var group in groups)
            {
                var cardId = $"search_grp_{group.Key.OwnerName}";
                ImGuiTheme.BeginCard(cardId);
                ImGui.PushStyleColor(ImGuiCol.Text, ImGuiTheme.Accent);
                ImGui.TextUnformatted(group.Key.OwnerName);
                ImGui.PopStyleColor();
                ImGui.SameLine(0f, 8f);
                ImGuiTheme.Badge($"{group.Count()}", ImGuiTheme.Accent);

                var btnLabel = $"Abrir aba ->##nav_{group.Key.PageId}";
                var btnW = ImGui.CalcTextSize("Abrir aba ->").X + 18f;
                var rightEdge = ImGui.GetWindowWidth() - ImGui.GetStyle().WindowPadding.X;
                if (ImGui.GetContentRegionAvail().X > btnW + 20f)
                {
                    ImGui.SameLine(rightEdge - btnW);
                }
                else
                {
                    ImGui.SameLine();
                }

                if (ImGui.SmallButton(btnLabel))
                {
                    onNavigateToPage(group.Key.PageId);
                }

                ImGui.Separator();
                ImGui.Spacing();

                foreach (var entry in group)
                {
                    DrawInlineSettingEditor(entry);
                }

                ImGuiTheme.EndCard();
            }
        }

        internal static void DrawQuickControlCenter(
            IReadOnlyCollection<PluginContainer> enabledPlugins,
            Action<string> onNavigateToPage)
        {
            var index = GetOrBuildIndex(enabledPlugins);
            var activeAutoCount = 0;
            var totalAutoCount = 0;
            foreach (var entry in index)
            {
                if (entry.IsAutomation &&
                    entry.Field.FieldType == typeof(bool) &&
                    AllAutomationFieldNames.Contains(entry.Field.Name, StringComparer.Ordinal))
                {
                    totalAutoCount++;
                    if (entry.Field.GetValue(entry.Target) is bool b && b)
                    {
                        activeAutoCount++;
                    }
                }
            }

            ImGuiTheme.SectionHeader(
                "Painel Rapido",
                "Controle central de automacoes, seguranca e opcoes mais usadas. Use Ctrl+F para buscar qualquer config.");

            // Status / Safety Hero Card
            ImGuiTheme.BeginCard("qc_status");
            ImGui.PushStyleColor(ImGuiCol.Text, ImGuiTheme.TextBright);
            ImGui.TextUnformatted("Status de Automacoes:");
            ImGui.PopStyleColor();
            ImGui.SameLine(0f, 8f);
            ImGuiTheme.Badge(
                activeAutoCount == 0 ? "NENHUMA ATIVA (SEGURO)" : $"{activeAutoCount}/{totalAutoCount} ATIVAS",
                activeAutoCount == 0 ? ImGuiTheme.Success : ImGuiTheme.Warning);

            var killW = ImGui.CalcTextSize("Desligar TODAS Automacoes").X + 20f;
            var rightKillEdge = ImGui.GetWindowWidth() - ImGui.GetStyle().WindowPadding.X;
            ImGui.SameLine(MathF.Max(ImGui.GetItemRectMax().X - ImGui.GetWindowPos().X + 12f, rightKillEdge - killW));
            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.55f, 0.16f, 0.18f, 0.90f));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.72f, 0.22f, 0.25f, 1f));
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(0.45f, 0.12f, 0.14f, 1f));
            if (ImGui.SmallButton("Desligar TODAS Automacoes##QcKillAll"))
            {
                DisableAllAutomations(index);
            }
            ImGui.PopStyleColor(3);

            ImGui.Spacing();
            var ro = Core.GHSettings.ReadOnlyMode;
            if (ImGuiTheme.ToggleSwitch(
                "qc_readonly",
                ref ro,
                "Modo Seguro (ReadOnlyMode)",
                "Bloqueia TODO input simulado de mouse/teclado globalmente.",
                "Global"))
            {
                Core.GHSettings.ReadOnlyMode = ro;
                CoroutineHandler.RaiseEvent(GameHelperEvents.TimeToSaveAllSettings);
            }
            ImGuiTheme.EndCard();

            // Combat Automations Card
            DrawQuickCard(
                "qc_combat_auto",
                "Automacoes de Combate",
                "WorldDrawing",
                index,
                new[] { "AutoSteerDodge", "AutoBurstSync", "EnableCombatHitLab" },
                onNavigateToPage);

            // Farm & Economy Automations Card
            DrawQuickCard(
                "qc_farm_auto",
                "Automacoes de Farm & Economia",
                "LootValue",
                index,
                new[]
                {
                    "EnableBulkRoller",
                    "EnableAutoVendor",
                    "EnableAutoCraft",
                    "EnableAngeAutoTrader",
                    "EnableAutoPlaceExplosives",
                    "EnableVoiceCallouts",
                },
                onNavigateToPage);

            // QoL & Visuals Card
            DrawQuickCard(
                "qc_qol",
                "Qualidade de Vida & Visuais",
                null,
                index,
                new[]
                {
                    "ZenModeAutoDeclutter",
                    "HideOverlayFromCapture",
                    "ShowBulkAutomationPanel",
                    "ShowGroundEffectHitboxes",
                    "ShowSafeSpotSuggestion",
                },
                onNavigateToPage);
        }

        private static void DrawQuickCard(
            string cardId,
            string title,
            string? fallbackPluginName,
            List<IndexedSetting> index,
            string[] fieldNames,
            Action<string> onNavigateToPage)
        {
            var items = new List<IndexedSetting>();
            foreach (var name in fieldNames)
            {
                var found = index.FirstOrDefault(x => string.Equals(x.Field.Name, name, StringComparison.Ordinal));
                if (found != null)
                {
                    items.Add(found);
                }
            }

            if (items.Count == 0)
            {
                return;
            }

            ImGuiTheme.BeginCard(cardId, title);
            foreach (var entry in items)
            {
                var val = entry.Field.GetValue(entry.Target) is bool b && b;
                if (ImGuiTheme.ToggleSwitch(
                    $"qc_{entry.OwnerName}_{entry.Field.Name}",
                    ref val,
                    entry.DisplayName,
                    entry.Description,
                    entry.HotkeyHint))
                {
                    ApplyValue(entry, val);
                }

                var jumpLabel = $"Config ->##qc_jmp_{entry.OwnerName}_{entry.Field.Name}";
                var jumpW = ImGui.CalcTextSize("Config ->").X + 16f;
                var rightJumpEdge = ImGui.GetWindowWidth() - ImGui.GetStyle().WindowPadding.X;
                ImGui.SameLine(MathF.Max(ImGui.GetItemRectMax().X - ImGui.GetWindowPos().X + 8f, rightJumpEdge - jumpW));
                if (ImGui.SmallButton(jumpLabel))
                {
                    onNavigateToPage(entry.PageId);
                }

                ImGui.Spacing();
            }

            ImGuiTheme.EndCard();
        }

        private static void DisableAllAutomations(List<IndexedSetting> index)
        {
            var changed = false;
            foreach (var entry in index)
            {
                if (entry.Field.FieldType == typeof(bool) &&
                    AllAutomationFieldNames.Contains(entry.Field.Name, StringComparer.Ordinal))
                {
                    if (entry.Field.GetValue(entry.Target) is bool b && b)
                    {
                        entry.Field.SetValue(entry.Target, false);
                        changed = true;
                    }
                }
            }

            if (changed)
            {
                CoroutineHandler.RaiseEvent(GameHelperEvents.TimeToSaveAllSettings);
            }
        }

        private static void DrawInlineSettingEditor(IndexedSetting entry)
        {
            var ft = entry.Field.FieldType;
            var uid = $"{entry.OwnerName}_{entry.Field.Name}";

            if (ft == typeof(bool))
            {
                var v = entry.Field.GetValue(entry.Target) is bool b && b;
                if (ImGuiTheme.ToggleSwitch(uid, ref v, entry.DisplayName, entry.Description, entry.HotkeyHint))
                {
                    ApplyValue(entry, v);
                }

                ImGui.Spacing();
                return;
            }

            ImGui.PushID(uid);
            ImGui.AlignTextToFramePadding();
            ImGui.PushStyleColor(ImGuiCol.Text, ImGuiTheme.TextBright);
            ImGui.TextUnformatted(entry.DisplayName);
            ImGui.PopStyleColor();
            if (!string.IsNullOrEmpty(entry.HotkeyHint))
            {
                ImGui.SameLine(0f, 8f);
                ImGuiTheme.Badge(entry.HotkeyHint, ImGuiTheme.Accent);
            }

            var rightValEdge = ImGui.GetWindowWidth() - ImGui.GetStyle().WindowPadding.X;
            ImGui.SameLine(MathF.Max(ImGui.GetItemRectMax().X - ImGui.GetWindowPos().X + 14f, rightValEdge - 230f));

            if (ft == typeof(int))
            {
                var v = entry.Field.GetValue(entry.Target) is int iv ? iv : 0;
                ImGui.SetNextItemWidth(120f);
                if (ImGui.DragInt("##val", ref v, 1f))
                {
                    ApplyValue(entry, v);
                }
            }
            else if (ft == typeof(float))
            {
                var v = entry.Field.GetValue(entry.Target) is float fv ? fv : 0f;
                ImGui.SetNextItemWidth(120f);
                if (ImGui.DragFloat("##val", ref v, 0.05f, 0f, 0f, "%.2f"))
                {
                    ApplyValue(entry, v);
                }
            }
            else if (ft == typeof(string))
            {
                var v = entry.Field.GetValue(entry.Target) as string ?? string.Empty;
                ImGui.SetNextItemWidth(220f);
                if (ImGui.InputText("##val", ref v, 256))
                {
                    ApplyValue(entry, v);
                }
            }
            else if (ft == typeof(VK))
            {
                var current = entry.Field.GetValue(entry.Target) is VK vk ? vk : VK.F12;
                var options = CommonVirtualKeys.Contains(current)
                    ? CommonVirtualKeys
                    : CommonVirtualKeys.Append(current).ToArray();
                var labels = options.Select(k => k.ToString()).ToArray();
                var idx = Array.IndexOf(options, current);
                ImGui.SetNextItemWidth(120f);
                if (ImGui.Combo("##val", ref idx, labels, labels.Length) && idx >= 0 && idx < options.Length)
                {
                    ApplyValue(entry, options[idx]);
                }
            }
            else if (ft.IsEnum)
            {
                var current = entry.Field.GetValue(entry.Target);
                var names = Enum.GetNames(ft);
                var values = Enum.GetValues(ft);
                var idx = 0;
                for (var i = 0; i < values.Length; i++)
                {
                    if (Equals(values.GetValue(i), current))
                    {
                        idx = i;
                        break;
                    }
                }

                ImGui.SetNextItemWidth(160f);
                if (ImGui.Combo("##val", ref idx, names, names.Length) && idx >= 0 && idx < values.Length)
                {
                    var next = values.GetValue(idx);
                    if (next != null)
                    {
                        ApplyValue(entry, next);
                    }
                }
            }

            if (!string.IsNullOrEmpty(entry.Description))
            {
                ImGui.PushStyleColor(ImGuiCol.Text, ImGuiTheme.TextMuted);
                ImGui.TextWrapped(entry.Description);
                ImGui.PopStyleColor();
            }

            ImGui.PopID();
            ImGui.Spacing();
        }

        private static void ApplyValue(IndexedSetting entry, object value)
        {
            entry.Field.SetValue(entry.Target, value);
            if (string.Equals(entry.Field.Name, "EnableVoiceCallouts", StringComparison.Ordinal) && value is bool vb)
            {
                VoiceCalloutEngine.Enabled = vb;
            }

            CoroutineHandler.RaiseEvent(GameHelperEvents.TimeToSaveAllSettings);
        }

        private static bool Matches(IndexedSetting entry, string[] tokens, SearchFilter filter)
        {
            switch (filter)
            {
                case SearchFilter.Automations:
                    if (!entry.IsAutomation) return false;
                    break;
                case SearchFilter.Combat:
                    if (!string.Equals(entry.Category, "Combate", StringComparison.OrdinalIgnoreCase)) return false;
                    break;
                case SearchFilter.Loot:
                    if (!string.Equals(entry.Category, "Loot", StringComparison.OrdinalIgnoreCase)) return false;
                    break;
                case SearchFilter.EnabledOnly:
                    if (entry.Field.FieldType != typeof(bool) || entry.Field.GetValue(entry.Target) is not true) return false;
                    break;
                case SearchFilter.DisabledOnly:
                    if (entry.Field.FieldType != typeof(bool) || entry.Field.GetValue(entry.Target) is not false) return false;
                    break;
            }

            for (var i = 0; i < tokens.Length; i++)
            {
                if (!entry.SearchHaystack.Contains(tokens[i], StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return true;
        }

        private static List<IndexedSetting> GetOrBuildIndex(IReadOnlyCollection<PluginContainer> enabledPlugins)
        {
            var sigBuilder = new StringBuilder();
            sigBuilder.Append(enabledPlugins.Count);
            foreach (var p in enabledPlugins)
            {
                sigBuilder.Append('|').Append(p.Name);
            }

            var sig = sigBuilder.ToString();
            if (string.Equals(sig, cachedSignature, StringComparison.Ordinal))
            {
                return cachedIndex;
            }

            var next = new List<IndexedSetting>(160);
            IndexTarget(next, "Core", "core:general", Core.GHSettings);

            foreach (var container in enabledPlugins)
            {
                var settingsField = container.Plugin.GetType().GetField(
                    "Settings",
                    BindingFlags.Public | BindingFlags.Instance);
                if (settingsField == null)
                {
                    continue;
                }

                var settingsObj = settingsField.GetValue(container.Plugin);
                if (settingsObj == null)
                {
                    continue;
                }

                IndexTarget(next, container.Name, $"plugin:{container.Name}", settingsObj);
            }

            cachedIndex = next;
            cachedSignature = sig;
            return cachedIndex;
        }

        private static void IndexTarget(List<IndexedSetting> list, string ownerName, string pageId, object target)
        {
            var fields = target.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance);
            foreach (var field in fields)
            {
                if (field.IsStatic || field.GetCustomAttribute<JsonIgnoreAttribute>() != null)
                {
                    continue;
                }

                var ft = field.FieldType;
                if (ft != typeof(bool) &&
                    ft != typeof(int) &&
                    ft != typeof(float) &&
                    ft != typeof(string) &&
                    !ft.IsEnum)
                {
                    continue;
                }

                string displayName;
                string description;
                string category;
                string aliases;
                bool isAutomation;
                string? hotkeyHint;

                if (CuratedMeta.TryGetValue(field.Name, out var meta))
                {
                    displayName = meta.DisplayName;
                    description = meta.Description;
                    category = meta.Category;
                    aliases = meta.Aliases;
                    isAutomation = meta.IsAutomation;
                    hotkeyHint = meta.HotkeyHint;
                }
                else
                {
                    displayName = SplitCamelCase(field.Name);
                    description = string.Empty;
                    category = InferCategory(ownerName);
                    aliases = string.Empty;
                    isAutomation = false;
                    hotkeyHint = null;
                }

                var haystack = NormalizeForSearch(
                    $"{ownerName} {field.Name} {displayName} {description} {category} {aliases} {hotkeyHint}");
                list.Add(new IndexedSetting
                {
                    OwnerName = ownerName,
                    PageId = pageId,
                    Target = target,
                    Field = field,
                    DisplayName = displayName,
                    Description = description,
                    Category = category,
                    IsAutomation = isAutomation,
                    HotkeyHint = hotkeyHint,
                    SearchHaystack = haystack,
                });
            }
        }

        private static string InferCategory(string ownerName)
        {
            if (string.Equals(ownerName, "Core", StringComparison.OrdinalIgnoreCase))
            {
                return "Core";
            }

            if (ownerName.Contains("World", StringComparison.OrdinalIgnoreCase) ||
                ownerName.Contains("Health", StringComparison.OrdinalIgnoreCase) ||
                ownerName.Contains("Buff", StringComparison.OrdinalIgnoreCase) ||
                ownerName.Contains("AutoHotKey", StringComparison.OrdinalIgnoreCase))
            {
                return "Combate";
            }

            if (ownerName.Contains("Loot", StringComparison.OrdinalIgnoreCase) ||
                ownerName.Contains("Stash", StringComparison.OrdinalIgnoreCase) ||
                ownerName.Contains("Pickup", StringComparison.OrdinalIgnoreCase) ||
                ownerName.Contains("Trade", StringComparison.OrdinalIgnoreCase))
            {
                return "Loot";
            }

            return "Map & Mechanics";
        }

        private static string SplitCamelCase(string input)
        {
            if (string.IsNullOrEmpty(input))
            {
                return input;
            }

            var sb = new StringBuilder(input.Length + 8);
            sb.Append(input[0]);
            for (var i = 1; i < input.Length; i++)
            {
                var c = input[i];
                var prev = input[i - 1];
                if (char.IsUpper(c) && (char.IsLower(prev) || char.IsDigit(prev)))
                {
                    sb.Append(' ');
                }
                else if (c == '_')
                {
                    sb.Append(' ');
                    continue;
                }

                sb.Append(c);
            }

            return sb.ToString();
        }

        private static string[] TokenizeQuery(string query)
        {
            if (string.IsNullOrWhiteSpace(query))
            {
                return Array.Empty<string>();
            }

            var normalized = NormalizeForSearch(query);
            return normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }

        private static string NormalizeForSearch(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }

            var formD = text.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(formD.Length);
            for (var i = 0; i < formD.Length; i++)
            {
                var ch = formD[i];
                var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
                if (cat != UnicodeCategory.NonSpacingMark)
                {
                    sb.Append(char.ToLowerInvariant(ch));
                }
            }

            return sb.ToString().Normalize(NormalizationForm.FormC);
        }
    }
}
