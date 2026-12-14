using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("qOptimizer", "vexikoff", "1.0.0")]
    [Description("Adjusts server frame rate, garbage collection, artificial intelligence, wildlife, autosave interval, turrets and entity budgets to reduce load.")]
    public class qOptimizer : RustPlugin
    {
        private const string useperm = "qoptimizer.use";
        private const string adminperm = "qoptimizer.admin";

        private config cfg;
        private readonly Dictionary<string, string> orig = new Dictionary<string, string>();
        private readonly List<BaseEntity> animals = new List<BaseEntity>();
        private readonly List<AutoTurret> turrets = new List<AutoTurret>();
        private readonly HashSet<AutoTurret> slept = new HashSet<AutoTurret>();
        private readonly List<Vector3> apos = new List<Vector3>();
        private readonly List<BaseEntity> killlist = new List<BaseEntity>();
        private readonly Dictionary<ulong, float> cmdcd = new Dictionary<ulong, float>();
        private readonly string[] mods = { "fps", "gc", "ai", "wild", "save", "turret", "budget" };
        private readonly string[] budgets =
        {
            "ioentity.framebudgetelectrichighpriorityms",
            "ioentity.framebudgetelectriclowpriorityms",
            "ioentity.framebudgetfluidms",
            "ioentity.framebudgetkineticms",
            "ioentity.framebudgetgenericms",
            "ioentity.framebudgetindustrialms",
            "autoturret.scan_budget_ms",
            "guntrap.gun_trap_budget_ms",
            "growableentity.framebudgetms"
        };
        private readonly string[] delays = { "ioentity.responsetime" };

        private Timer pulsetimer;
        private Timer wildtimer;
        private Timer turrettimer;
        private float emptysince;
        private float lastgc;
        private bool fpslow;
        private bool aifrozen;
        private int awildidx;
        private int aturretidx;

        private class config
        {
            public fpscfg fps { get; set; } = new fpscfg();
            public gccfg gc { get; set; } = new gccfg();
            public aicfg ai { get; set; } = new aicfg();
            public wildcfg wild { get; set; } = new wildcfg();
            public savecfg save { get; set; } = new savecfg();
            public turretcfg turret { get; set; } = new turretcfg();
            public budgetcfg budget { get; set; } = new budgetcfg();
        }

        private class fpscfg
        {
            public bool enabled { get; set; } = false;
            public int limit { get; set; } = 10;
            public int emptymin { get; set; } = 10;
        }

        private class gccfg
        {
            public bool enabled { get; set; } = false;
            public int interval { get; set; } = 30;
            public int maxply { get; set; } = 0;
            public int cooldown { get; set; } = 10;
        }

        private class aicfg
        {
            public bool enabled { get; set; } = false;
            public int emptymin { get; set; } = 10;
        }

        private class wildcfg
        {
            public bool enabled { get; set; } = false;
            public int radius { get; set; } = 500;
            public int seconds { get; set; } = 5;
            public int batch { get; set; } = 100;
        }

        private class savecfg
        {
            public bool enabled { get; set; } = false;
            public int interval { get; set; } = 600;
        }

        private class turretcfg
        {
            public bool enabled { get; set; } = false;
            public int radius { get; set; } = 500;
            public int seconds { get; set; } = 5;
            public int batch { get; set; } = 100;
        }

        private class budgetcfg
        {
            public bool enabled { get; set; } = false;
            public float scale { get; set; } = 0.5f;
        }

        protected override void LoadDefaultConfig()
        {
            cfg = new config();
            SaveConfig();
        }

        protected override void LoadConfig()
        {
            base.LoadConfig();
            try
            {
                cfg = Config.ReadObject<config>();
            }
            catch
            {
                log("invalid config, defaults loaded");
                LoadDefaultConfig();
                return;
            }
            if (cfg == null)
            {
                LoadDefaultConfig();
                return;
            }
            clampcfg();
        }

        protected override void SaveConfig()
        {
            Config.WriteObject(cfg, true);
        }

        protected override void LoadDefaultMessages()
        {
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["noperm"] = "You do not have permission to use this command.",
                ["cooldown"] = "Please wait {0}s before using this command again.",
                ["usage"] = "Usage: /qopt <status|enable|disable|gc> [module]. Modules: fps, gc, ai, wild, save, turret, budget.",
                ["unknown"] = "Unknown module or subcommand: {0}",
                ["enabled"] = "Module {0} enabled.",
                ["disabled"] = "Module {0} disabled.",
                ["alreadyon"] = "Module {0} is already enabled.",
                ["alreadyoff"] = "Module {0} is already disabled.",
                ["gcrun"] = "Garbage collection triggered.",
                ["gcdeny"] = "Garbage collection is on cooldown ({0}s left).",
                ["statushead"] = "qOptimizer status (online: {0}):",
                ["statusline"] = "{0}: {1}",
                ["on"] = "ON",
                ["off"] = "OFF"
            }, this);
        }

        private void Init()
        {
            permission.RegisterPermission(useperm, this);
            permission.RegisterPermission(adminperm, this);
            Unsubscribe(nameof(OnPlayerConnected));
            Unsubscribe(nameof(OnEntitySpawned));
            Unsubscribe(nameof(OnEntityKill));
            if (cfg == null)
            {
                cfg = new config();
            }
            clampcfg();
            syncsubs();
            log("loaded");
        }

        private void OnServerInitialized()
        {
            if (cfg == null)
            {
                return;
            }
            for (int i = 0; i < mods.Length; i++)
            {
                if (ison(mods[i]))
                {
                    apply(mods[i]);
                }
            }
        }

        private void Unload()
        {
            fpsrevert();
            airevert();
            unsnap("server.saveinterval");
            budgetrevert();
            wakeall();
            stoppulse();
            stopwild();
            stopturret();
            Unsubscribe(nameof(OnPlayerConnected));
            Unsubscribe(nameof(OnEntitySpawned));
            Unsubscribe(nameof(OnEntityKill));
            animals.Clear();
            turrets.Clear();
            slept.Clear();
            apos.Clear();
            killlist.Clear();
            orig.Clear();
            cmdcd.Clear();
            log("unloaded, changes reverted");
        }

        private void OnPlayerConnected(BasePlayer player)
        {
            emptysince = 0f;
            fpsrevert();
            airevert();
        }

        private void OnEntitySpawned(BaseEntity ent)
        {
            if (ent == null)
            {
                return;
            }
            if (cfg.wild.enabled && ent is BaseAnimalNPC)
            {
                animals.Add(ent);
            }
            if (cfg.turret.enabled && ent is AutoTurret)
            {
                turrets.Add((AutoTurret)ent);
            }
        }

        private void OnEntityKill(BaseEntity ent)
        {
            if (ent == null)
            {
                return;
            }
            if (cfg.wild.enabled)
            {
                animals.Remove(ent);
            }
            if (cfg.turret.enabled)
            {
                AutoTurret tur = ent as AutoTurret;
                if (tur != null)
                {
                    turrets.Remove(tur);
                    slept.Remove(tur);
                }
            }
        }

        [ChatCommand("qopt")]
        private void cmdchat(BasePlayer player, string command, string[] args)
        {
            docmd(player, args);
        }

        [ConsoleCommand("qopt")]
        private void cmdconsole(ConsoleSystem.Arg arg)
        {
            string[] args = null;
            if (arg.Args != null && arg.Args.Length > 0)
            {
                args = new string[arg.Args.Length];
                for (int i = 0; i < arg.Args.Length; i++)
                {
                    args[i] = arg.GetString(i);
                }
            }
            docmd(arg.Player(), args);
        }

        private void docmd(BasePlayer player, string[] args)
        {
            if (!canuse(player))
            {
                reply(player, msg("noperm", player));
                return;
            }
            if (!cdok(player))
            {
                reply(player, string.Format(msg("cooldown", player), 2));
                return;
            }
            if (args == null || args.Length == 0)
            {
                status(player);
                return;
            }
            string sub = args[0].ToLower();
            if (sub == "status")
            {
                status(player);
                return;
            }
            if (sub == "help")
            {
                reply(player, msg("usage", player));
                return;
            }
            if (sub == "gc")
            {
                if (!canadm(player))
                {
                    reply(player, msg("noperm", player));
                    return;
                }
                dogc(player);
                return;
            }
            if (sub == "enable" || sub == "disable")
            {
                if (!canadm(player))
                {
                    reply(player, msg("noperm", player));
                    return;
                }
                if (args.Length < 2)
                {
                    reply(player, msg("usage", player));
                    return;
                }
                string m = args[1].ToLower();
                if (!valid(m))
                {
                    reply(player, string.Format(msg("unknown", player), m));
                    return;
                }
                bool on = sub == "enable";
                if (ison(m) == on)
                {
                    reply(player, string.Format(msg(on ? "alreadyon" : "alreadyoff", player), m));
                    return;
                }
                seton(m, on);
                if (on)
                {
                    apply(m);
                }
                else
                {
                    revert(m);
                }
                SaveConfig();
                reply(player, string.Format(msg(on ? "enabled" : "disabled", player), m));
                return;
            }
            reply(player, string.Format(msg("unknown", player), sub));
        }

        private void dogc(BasePlayer player)
        {
            float now = Time.realtimeSinceStartup;
            float wait = cfg.gc.cooldown * 60f;
            float left = wait - (now - lastgc);
            if (left > 0f)
            {
                reply(player, string.Format(msg("gcdeny", player), Mathf.CeilToInt(left)));
                return;
            }
            ConsoleSystem.Run(ConsoleSystem.Option.Server.Quiet(), "gc.collect");
            lastgc = now;
            log("manual gc.collect executed");
            reply(player, msg("gcrun", player));
        }

        private void status(BasePlayer player)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append(string.Format(msg("statushead", player), BasePlayer.activePlayerList.Count));
            for (int i = 0; i < mods.Length; i++)
            {
                sb.Append("\n");
                sb.Append(string.Format(msg("statusline", player), mods[i], msg(ison(mods[i]) ? "on" : "off", player)));
            }
            reply(player, sb.ToString());
        }

        private void apply(string m)
        {
            try
            {
                switch (m)
                {
                    case "fps":
                        log("fps module enabled");
                        startpulse();
                        break;
                    case "ai":
                        log("ai module enabled");
                        startpulse();
                        break;
                    case "gc":
                        log("gc module enabled");
                        startpulse();
                        lastgc = Time.realtimeSinceStartup;
                        break;
                    case "wild":
                        log("wild module enabled");
                        wildfill();
                        startwild();
                        break;
                    case "turret":
                        log("turret module enabled");
                        turretfill();
                        startturret();
                        break;
                    case "save":
                        snap("server.saveinterval");
                        setvar("server.saveinterval", cfg.save.interval.ToString());
                        log("server.saveinterval set to " + cfg.save.interval);
                        break;
                    case "budget":
                        budgetapply();
                        log("entity budgets scaled to " + cfg.budget.scale);
                        break;
                }
            }
            catch (Exception e)
            {
                log("error applying " + m + ": " + e.Message);
            }
            syncsubs();
        }

        private void revert(string m)
        {
            try
            {
                switch (m)
                {
                    case "fps":
                        fpsrevert();
                        log("fps module disabled");
                        chkpulse();
                        break;
                    case "ai":
                        airevert();
                        log("ai module disabled");
                        chkpulse();
                        break;
                    case "gc":
                        log("gc module disabled");
                        chkpulse();
                        break;
                    case "wild":
                        stopwild();
                        animals.Clear();
                        awildidx = 0;
                        log("wild module disabled");
                        break;
                    case "turret":
                        stopturret();
                        wakeall();
                        turrets.Clear();
                        aturretidx = 0;
                        log("turret module disabled");
                        break;
                    case "save":
                        unsnap("server.saveinterval");
                        log("server.saveinterval restored");
                        break;
                    case "budget":
                        budgetrevert();
                        log("entity budgets restored");
                        break;
                }
            }
            catch (Exception e)
            {
                log("error reverting " + m + ": " + e.Message);
            }
            syncsubs();
        }

        private void startpulse()
        {
            if (pulsetimer == null)
            {
                pulsetimer = timer.Every(5f, pulse);
            }
        }

        private void stoppulse()
        {
            if (pulsetimer != null)
            {
                pulsetimer.Destroy();
                pulsetimer = null;
            }
        }

        private void chkpulse()
        {
            if (!cfg.fps.enabled && !cfg.ai.enabled && !cfg.gc.enabled)
            {
                stoppulse();
            }
        }

        private void startwild()
        {
            if (wildtimer == null)
            {
                wildtimer = timer.Every(cfg.wild.seconds, wildscan);
            }
        }

        private void stopwild()
        {
            if (wildtimer != null)
            {
                wildtimer.Destroy();
                wildtimer = null;
            }
        }

        private void startturret()
        {
            if (turrettimer == null)
            {
                turrettimer = timer.Every(cfg.turret.seconds, turretscan);
            }
        }

        private void stopturret()
        {
            if (turrettimer != null)
            {
                turrettimer.Destroy();
                turrettimer = null;
            }
        }

        private void pulse()
        {
            int online = BasePlayer.activePlayerList.Count;
            float now = Time.realtimeSinceStartup;
            if (online == 0)
            {
                if (emptysince <= 0f)
                {
                    emptysince = now;
                }
            }
            else
            {
                emptysince = 0f;
                fpsrevert();
                airevert();
            }
            if (cfg.fps.enabled && online == 0 && emptysince > 0f && now - emptysince >= cfg.fps.emptymin * 60f && !fpslow)
            {
                fpsapply();
            }
            if (cfg.ai.enabled && online == 0 && emptysince > 0f && now - emptysince >= cfg.ai.emptymin * 60f && !aifrozen)
            {
                aiapply();
            }
            if (cfg.gc.enabled && online <= cfg.gc.maxply && now - lastgc >= cfg.gc.interval * 60f)
            {
                ConsoleSystem.Run(ConsoleSystem.Option.Server.Quiet(), "gc.collect");
                lastgc = now;
                log("automatic gc.collect executed");
            }
        }

        private void fpsapply()
        {
            if (fpslow)
            {
                return;
            }
            snap("fps.limit");
            setvar("fps.limit", cfg.fps.limit.ToString());
            fpslow = true;
            log("fps.limit lowered to " + cfg.fps.limit);
        }

        private void fpsrevert()
        {
            if (fpslow)
            {
                unsnap("fps.limit");
                fpslow = false;
                log("fps.limit restored");
            }
        }

        private void aiapply()
        {
            if (aifrozen)
            {
                return;
            }
            snap("ai.think");
            snap("ai.move");
            setvar("ai.think", "false");
            setvar("ai.move", "false");
            aifrozen = true;
            log("ai frozen");
        }

        private void airevert()
        {
            if (aifrozen)
            {
                unsnap("ai.think");
                unsnap("ai.move");
                aifrozen = false;
                log("ai unfrozen");
            }
        }

        private void budgetapply()
        {
            for (int i = 0; i < budgets.Length; i++)
            {
                string n = budgets[i];
                snap(n);
                float v;
                if (float.TryParse(getvar(n), NumberStyles.Float, CultureInfo.InvariantCulture, out v))
                {
                    setvar(n, (v * cfg.budget.scale).ToString(CultureInfo.InvariantCulture));
                }
            }
            for (int i = 0; i < delays.Length; i++)
            {
                string n = delays[i];
                snap(n);
                float v;
                if (float.TryParse(getvar(n), NumberStyles.Float, CultureInfo.InvariantCulture, out v) && cfg.budget.scale > 0f)
                {
                    setvar(n, (v / cfg.budget.scale).ToString(CultureInfo.InvariantCulture));
                }
            }
        }

        private void budgetrevert()
        {
            for (int i = 0; i < budgets.Length; i++)
            {
                unsnap(budgets[i]);
            }
            for (int i = 0; i < delays.Length; i++)
            {
                unsnap(delays[i]);
            }
        }

        private void wildfill()
        {
            foreach (var net in BaseNetworkable.serverEntities)
            {
                BaseEntity ent = net as BaseEntity;
                if (ent != null && !ent.IsDestroyed && ent is BaseAnimalNPC)
                {
                    animals.Add(ent);
                }
            }
        }

        private void turretfill()
        {
            foreach (var net in BaseNetworkable.serverEntities)
            {
                BaseEntity ent = net as BaseEntity;
                if (ent != null && !ent.IsDestroyed && ent is AutoTurret)
                {
                    turrets.Add((AutoTurret)ent);
                }
            }
        }

        private void wildscan()
        {
            if (animals.Count == 0)
            {
                awildidx = 0;
                return;
            }
            getpos();
            if (apos.Count == 0)
            {
                return;
            }
            float r2 = cfg.wild.radius * cfg.wild.radius;
            int batch = cfg.wild.batch;
            if (batch > animals.Count)
            {
                batch = animals.Count;
            }
            killlist.Clear();
            for (int i = 0; i < batch; i++)
            {
                if (awildidx >= animals.Count)
                {
                    awildidx = 0;
                }
                BaseEntity ent = animals[awildidx];
                awildidx++;
                if (ent == null || ent.IsDestroyed)
                {
                    continue;
                }
                if (!near(ent.transform.position, r2))
                {
                    killlist.Add(ent);
                }
            }
            for (int i = 0; i < killlist.Count; i++)
            {
                killlist[i].Kill(BaseNetworkable.DestroyMode.None);
            }
        }

        private void turretscan()
        {
            if (turrets.Count == 0)
            {
                aturretidx = 0;
                return;
            }
            getpos();
            float r2 = cfg.turret.radius * cfg.turret.radius;
            int batch = cfg.turret.batch;
            if (batch > turrets.Count)
            {
                batch = turrets.Count;
            }
            for (int i = 0; i < batch; i++)
            {
                if (aturretidx >= turrets.Count)
                {
                    aturretidx = 0;
                }
                AutoTurret tur = turrets[aturretidx];
                aturretidx++;
                if (tur == null || tur.IsDestroyed)
                {
                    continue;
                }
                if (!near(tur.transform.position, r2))
                {
                    if (!tur.IsOffline() && tur.IsPowered())
                    {
                        tur.InitiateShutdown();
                        slept.Add(tur);
                    }
                }
                else if (slept.Contains(tur))
                {
                    if (tur.IsPowered() && tur.IsOffline())
                    {
                        tur.InitiateStartup();
                    }
                    slept.Remove(tur);
                }
            }
        }

        private void wakeall()
        {
            int count = 0;
            foreach (var tur in slept)
            {
                if (tur != null && !tur.IsDestroyed && tur.IsPowered() && tur.IsOffline())
                {
                    tur.InitiateStartup();
                    count++;
                }
            }
            slept.Clear();
            if (count > 0)
            {
                log("woke " + count + " turrets");
            }
        }

        private void getpos()
        {
            apos.Clear();
            foreach (var p in BasePlayer.activePlayerList)
            {
                if (p != null && !p.IsDestroyed)
                {
                    apos.Add(p.transform.position);
                }
            }
        }

        private bool near(Vector3 pos, float r2)
        {
            for (int i = 0; i < apos.Count; i++)
            {
                if ((pos - apos[i]).sqrMagnitude <= r2)
                {
                    return true;
                }
            }
            return false;
        }

        private string getvar(string name)
        {
            ConsoleSystem.Command cmd;
            if (ConsoleSystem.Index.Server.Dict.TryGetValue(name, out cmd))
            {
                return cmd.String;
            }
            return null;
        }

        private void setvar(string name, string value)
        {
            ConsoleSystem.Run(ConsoleSystem.Option.Server.Quiet(), name + " " + value);
        }

        private void snap(string name)
        {
            if (!orig.ContainsKey(name))
            {
                orig[name] = getvar(name);
            }
        }

        private void unsnap(string name)
        {
            string v;
            if (orig.TryGetValue(name, out v))
            {
                if (v != null)
                {
                    setvar(name, v);
                }
                orig.Remove(name);
            }
        }

        private void syncsubs()
        {
            if (cfg.wild.enabled || cfg.turret.enabled)
            {
                Subscribe(nameof(OnEntitySpawned));
                Subscribe(nameof(OnEntityKill));
            }
            else
            {
                Unsubscribe(nameof(OnEntitySpawned));
                Unsubscribe(nameof(OnEntityKill));
            }
            if (cfg.fps.enabled || cfg.ai.enabled)
            {
                Subscribe(nameof(OnPlayerConnected));
            }
            else
            {
                Unsubscribe(nameof(OnPlayerConnected));
            }
        }

        private void clampcfg()
        {
            if (cfg.fps == null) cfg.fps = new fpscfg();
            if (cfg.gc == null) cfg.gc = new gccfg();
            if (cfg.ai == null) cfg.ai = new aicfg();
            if (cfg.wild == null) cfg.wild = new wildcfg();
            if (cfg.save == null) cfg.save = new savecfg();
            if (cfg.turret == null) cfg.turret = new turretcfg();
            if (cfg.budget == null) cfg.budget = new budgetcfg();
            cfg.fps.limit = ci(cfg.fps.limit, 1, 256);
            cfg.fps.emptymin = ci(cfg.fps.emptymin, 1, 1440);
            cfg.gc.interval = ci(cfg.gc.interval, 1, 1440);
            cfg.gc.maxply = ci(cfg.gc.maxply, 0, 1000);
            cfg.gc.cooldown = ci(cfg.gc.cooldown, 1, 1440);
            cfg.ai.emptymin = ci(cfg.ai.emptymin, 1, 1440);
            cfg.wild.radius = ci(cfg.wild.radius, 50, 5000);
            cfg.wild.seconds = ci(cfg.wild.seconds, 1, 300);
            cfg.wild.batch = ci(cfg.wild.batch, 1, 1000);
            cfg.save.interval = ci(cfg.save.interval, 60, 3600);
            cfg.turret.radius = ci(cfg.turret.radius, 50, 5000);
            cfg.turret.seconds = ci(cfg.turret.seconds, 1, 300);
            cfg.turret.batch = ci(cfg.turret.batch, 1, 1000);
            cfg.budget.scale = cf(cfg.budget.scale, 0.1f, 1f);
        }

        private int ci(int v, int lo, int hi)
        {
            if (v < lo) return lo;
            if (v > hi) return hi;
            return v;
        }

        private float cf(float v, float lo, float hi)
        {
            if (v < lo) return lo;
            if (v > hi) return hi;
            return v;
        }

        private bool valid(string m)
        {
            for (int i = 0; i < mods.Length; i++)
            {
                if (mods[i] == m)
                {
                    return true;
                }
            }
            return false;
        }

        private bool ison(string m)
        {
            switch (m)
            {
                case "fps": return cfg.fps.enabled;
                case "gc": return cfg.gc.enabled;
                case "ai": return cfg.ai.enabled;
                case "wild": return cfg.wild.enabled;
                case "save": return cfg.save.enabled;
                case "turret": return cfg.turret.enabled;
                case "budget": return cfg.budget.enabled;
            }
            return false;
        }

        private void seton(string m, bool on)
        {
            switch (m)
            {
                case "fps": cfg.fps.enabled = on; break;
                case "gc": cfg.gc.enabled = on; break;
                case "ai": cfg.ai.enabled = on; break;
                case "wild": cfg.wild.enabled = on; break;
                case "save": cfg.save.enabled = on; break;
                case "turret": cfg.turret.enabled = on; break;
                case "budget": cfg.budget.enabled = on; break;
            }
        }

        private bool canuse(BasePlayer player)
        {
            if (player == null)
            {
                return true;
            }
            string id = player.UserIDString;
            return permission.UserHasPermission(id, useperm) || permission.UserHasPermission(id, adminperm);
        }

        private bool canadm(BasePlayer player)
        {
            if (player == null)
            {
                return true;
            }
            return permission.UserHasPermission(player.UserIDString, adminperm);
        }

        private bool cdok(BasePlayer player)
        {
            if (player == null)
            {
                return true;
            }
            float now = Time.realtimeSinceStartup;
            float last;
            if (cmdcd.TryGetValue(player.userID, out last) && now - last < 2f)
            {
                return false;
            }
            cmdcd[player.userID] = now;
            return true;
        }

        private string msg(string key, BasePlayer player)
        {
            return lang.GetMessage(key, this, player == null ? null : player.UserIDString);
        }

        private void reply(BasePlayer player, string text)
        {
            if (player != null)
            {
                player.ChatMessage(text);
            }
            else
            {
                Puts(text);
            }
        }

        private void log(string text)
        {
            Puts(text);
        }
    }
}