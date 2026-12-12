namespace EOE1700Setup;

/// <summary>Ports tools/patch_europe1700_server.py so the installer does not need Python.</summary>
public static class EuropePatcher
{
    private static readonly string[] ServerFiles =
    {
        "Bannerlord.EOEPatches.dll", "BattleArtilleryReworked.dll", "ClansResourceAdder.dll",
        "CustomizableClanTier.dll", "Europe1700.dll", "RF_BattleAI.dll", "conf_clans_resource_adder.xml"
    };

    private static readonly string[] OptionalServerFiles =
    {
        "EOE.CampaignAI.dll", "EOE.Configuration.dll"
    };

    private const string ShimBlock =
        "\n<SubModule>\n" +
        "  <Name value=\"EOE1700 Server Resolver\" />\n" +
        "  <DLLName value=\"EOE1700ServerShim.dll\" />\n" +
        "  <SubModuleClassType value=\"EOE1700ServerShim.ResolverSubModule\" />\n" +
        "</SubModule>\n";

    public static void Patch(string europe1700Dir, string shimDllPath, Action<string>? log = null)
    {
        void L(string m) => log?.Invoke(m);

        var sm = Path.Combine(europe1700Dir, "SubModule.xml");
        EnsureShimSubmodule(sm);
        L("SubModule shim kontrol edildi");

        EditOnce(sm, new (string old, string neu)[]
        {
            ("<SubModuleClassType value=\"BattleArtilleryReworked.SubModule\" />\r\n      <Tags />",
             "<SubModuleClassType value=\"BattleArtilleryReworked.SubModule\" />\r\n      <Tags>\r\n        <Tag key=\"DedicatedServerType\" value=\"none\" />\r\n      </Tags>"),
            ("<SubModuleClassType value=\"BattleArtilleryReworked.SubModule\" />\n      <Tags />",
             "<SubModuleClassType value=\"BattleArtilleryReworked.SubModule\" />\n      <Tags>\n        <Tag key=\"DedicatedServerType\" value=\"none\" />\n      </Tags>"),
            ("<SubModuleClassType value=\"ClansResourceAdder.MySubModule\"/>\r\n            <Tags>\r\n                <Tag key=\"DedicatedServerType\" value=\"none\" />",
             "<SubModuleClassType value=\"ClansResourceAdder.MySubModule\"/>\r\n            <Tags>\r\n                "),
            ("<SubModuleClassType value=\"ClansResourceAdder.MySubModule\"/>\n            <Tags>\n                <Tag key=\"DedicatedServerType\" value=\"none\" />",
             "<SubModuleClassType value=\"ClansResourceAdder.MySubModule\"/>\n            <Tags>\n                "),
            ("<SubModuleClassType value=\"CustomizableClanTier.SubModule\"/>\r\n\t\t<Tags>\r\n\t\t\t<Tag key=\"DedicatedServerType\" value=\"none\" />",
             "<SubModuleClassType value=\"CustomizableClanTier.SubModule\"/>\r\n\t\t<Tags>\r\n\t\t\t"),
            ("<SubModuleClassType value=\"CustomizableClanTier.SubModule\"/>\n\t\t<Tags>\n\t\t\t<Tag key=\"DedicatedServerType\" value=\"none\" />",
             "<SubModuleClassType value=\"CustomizableClanTier.SubModule\"/>\n\t\t<Tags>\n\t\t\t"),
        });

        var pm = Path.Combine(europe1700Dir, "ModuleData", "project.mbproj");
        EditOnce(pm, new (string old, string neu)[]
        {
            ("  <file id=\"soln_action_sets\" name=\"ModuleData/action_sets.xml\" type=\"action_set\" />\r\n", ""),
            ("  <file id=\"soln_action_sets\" name=\"ModuleData/action_sets.xml\" type=\"action_set\" />\n", ""),
            ("  <file id=\"soln_collision_infos\" name=\"ModuleData/collision_infos.xml\" type=\"collision_infos\" />\r\n", ""),
            ("  <file id=\"soln_collision_infos\" name=\"ModuleData/collision_infos.xml\" type=\"collision_infos\" />\n", ""),
        });
        var pmBytes = File.ReadAllBytes(pm);
        if (pmBytes.Length == 0 || pmBytes[^1] != (byte)'\n')
            File.WriteAllBytes(pm, pmBytes.Concat(new byte[] { (byte)'\n' }).ToArray());

        var guns = Path.Combine(europe1700Dir, "ModuleData", "items", "items_guns.xml");
        if (File.Exists(guns))
        {
            EditOnce(guns, new (string old, string neu)[]
            {
                ("item_holsters=\"throwing_stone:throwing_stone_2\" value=\"1500\" is_merchandise=\"true\">\r\n    <ItemComponent>\r\n      <Weapon weapon_class=\"Stone\" ammo_class=\"Stone\" position=\"0.02, -.04, 0.01\" stack_amount=\"2\"",
                 "item_holsters=\"throwing_stone:throwing_stone_2\" value=\"1500\" is_merchandise=\"true\">\r\n    <ItemComponent>\r\n      <Weapon weapon_class=\"Stone\" ammo_class=\"Stone\" position=\"0.02, -.04, 0.01\" stack_amount=\"8\""),
                ("item_holsters=\"throwing_stone:throwing_stone_2\" value=\"1500\" is_merchandise=\"true\">\n    <ItemComponent>\n      <Weapon weapon_class=\"Stone\" ammo_class=\"Stone\" position=\"0.02, -.04, 0.01\" stack_amount=\"2\"",
                 "item_holsters=\"throwing_stone:throwing_stone_2\" value=\"1500\" is_merchandise=\"true\">\n    <ItemComponent>\n      <Weapon weapon_class=\"Stone\" ammo_class=\"Stone\" position=\"0.02, -.04, 0.01\" stack_amount=\"8\""),
            });
        }

        var src = Path.Combine(europe1700Dir, "bin", "Win64_Shipping_Client");
        var dst = Path.Combine(europe1700Dir, "bin", "Win64_Shipping_Server");
        Directory.CreateDirectory(dst);
        foreach (var f in ServerFiles)
        {
            var from = Path.Combine(src, f);
            if (!File.Exists(from)) throw new FileNotFoundException("EoE sunucu dosyasi yok: " + f, from);
            File.Copy(from, Path.Combine(dst, f), true);
        }
        foreach (var f in OptionalServerFiles)
        {
            var from = Path.Combine(src, f);
            if (File.Exists(from)) File.Copy(from, Path.Combine(dst, f), true);
        }
        L("EoE DLL'leri Win64_Shipping_Server'a kopyalandi");

        if (!File.Exists(shimDllPath)) throw new FileNotFoundException("Shim yok", shimDllPath);
        File.Copy(shimDllPath, Path.Combine(dst, "EOE1700ServerShim.dll"), true);
        L("Shim kopyalandi");

        var prefabs = Path.Combine(europe1700Dir, "Prefabs");
        var disabled = Path.Combine(europe1700Dir, "_Prefabs_disabled_on_server");
        if (Directory.Exists(prefabs) && !Directory.Exists(disabled))
        {
            Directory.Move(prefabs, disabled);
            L("Prefabs kapatildi");
        }
    }

    private static void EnsureShimSubmodule(string path)
    {
        var text = File.ReadAllText(path);
        if (text.Contains("EOE1700ServerShim.ResolverSubModule", StringComparison.Ordinal))
            return;
        var idx = text.IndexOf("<SubModules>", StringComparison.OrdinalIgnoreCase);
        if (idx < 0) throw new InvalidOperationException("SubModules bulunamadi: " + path);
        var insertAt = idx + "<SubModules>".Length;
        // skip whitespace/newlines after tag
        while (insertAt < text.Length && (text[insertAt] == '\r' || text[insertAt] == '\n' || text[insertAt] == ' '))
            insertAt++;
        text = text.Insert(insertAt, ShimBlock);
        File.WriteAllText(path, text);
    }

    private static void EditOnce(string path, (string old, string neu)[] pairs)
    {
        var data = File.ReadAllText(path);
        var changed = false;
        foreach (var (old, neu) in pairs)
        {
            var count = CountOccurrences(data, old);
            if (count == 1)
            {
                data = ReplaceFirst(data, old, neu);
                changed = true;
            }
            else if (count == 0)
            {
                // already applied or alternate line ending — ok if neu already present or optional
                continue;
            }
            else
            {
                throw new InvalidOperationException($"{path}: beklenen metin {count} kez bulundu");
            }
        }
        if (changed) File.WriteAllText(path, data);
    }

    private static int CountOccurrences(string hay, string needle)
    {
        int c = 0, i = 0;
        while ((i = hay.IndexOf(needle, i, StringComparison.Ordinal)) >= 0) { c++; i += needle.Length; }
        return c;
    }

    private static string ReplaceFirst(string hay, string old, string neu)
    {
        var i = hay.IndexOf(old, StringComparison.Ordinal);
        return i < 0 ? hay : hay.Substring(0, i) + neu + hay.Substring(i + old.Length);
    }
}
