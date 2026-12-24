#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Ro3Emu.ClientHooks
{
    /// <summary>One line of a conversation (a DialogueConfig row): the NPC that speaks it, its text and what it does.</summary>
    internal sealed class ScriptRow
    {
        public ScriptRow(int speaker, string text, string icon = "", params string[] action)
        {
            Speaker = speaker;
            Text = text;
            Icon = icon;
            Action = action;
        }

        /// <summary>The NPCConfig id whose name and portrait the client shows (_iTalkNPCID).</summary>
        public int Speaker { get; }
        public string Text { get; }
        /// <summary>An option's button icon; "" for a spoken line.</summary>
        public string Icon { get; }
        /// <summary>The row's _iEXECAction: an ActionConfig id and its arguments; empty for none.</summary>
        public string[] Action { get; }
        public bool IsOption => Icon.Length > 0;
    }

    /// <summary>
    /// The Christmas event 卡普拉的圣诞信 (docs/systems/christmas-letters.md): a fork addition and owner decision (2026-12-24),
    /// not original behavior. The client shows only conversations of its own DialogueConfig, so the hooks (ChristmasLetters)
    /// add these; the server (Ro3Emu.Server ChristmasLettersService) picks which one an NPC opens. Shared by both through a
    /// linked source file, so the ids cannot differ and the server's tests can check the whole script.
    /// <para><see cref="MsgId"/> goes up only, UTF-8 text: <see cref="Hello"/> once the rows are in (a client that does not say
    /// it is shown none of the event), and <see cref="Read"/> + a dialogue id when a conversation with a finish action was
    /// read to its end.</para>
    /// </summary>
    internal static class ChristmasScript
    {
        public const uint MsgId = 77094;
        public const string Hello = "hello", Read = "read ";

        /// <summary>The first id of the event's DialogueConfig and NPCInteractConfig rows, far above the client's own.</summary>
        public const long FirstDialogue = 99_400_000;
        private const long FirstText = 99_400_000_000;
        private const int RowsPerDialogue = 100;

        // NPCConfig rows the client ships.
        public const int Employee = 200015, Merchant = 100018, Grandmother = 100278, Grandfather = 100277, Ranger = 100270,
            Student = 100244, Dancer = 100206, Child = 100021;

        /// <summary>The letters' recipients, in the order of the script; a letter's number is its place from 1.</summary>
        public static readonly int[] Recipients = [Grandmother, Grandfather, Ranger, Student, Dancer, Child];
        public static int Letters => Recipients.Length;
        public const int Encounters = 8;

        public const long Opening = FirstDialogue;
        public const long Finale = FirstDialogue + 200, MerchantAfter = Finale + 3;
        public const long MerchantMet = FirstDialogue + 290, EmployeeMet = FirstDialogue + 291;
        /// <summary>The employee's offer accepted: finishing it takes the player to the merchant.</summary>
        public const long Escort = FirstDialogue + 292;
        private const long GoAlone = FirstDialogue + 293;

        // Of the conversations with options: the two endings and, for a recipient, the line after its letter.
        private const int FirstEnding = 1, SecondEnding = 2, AfterLine = 3;

        public static long Letter(int number) => FirstDialogue + number * 10;
        public static long LetterDone(int number) => Letter(number) + AfterLine;
        public static long Encounter(int number) => FirstDialogue + 100 + number * 10;
        public static long LettersLeft(int count) => FirstDialogue + 300 + count;
        public static long Clue(int map, int direction, bool evening) =>
            FirstDialogue + (evening ? 2000 : 1000) + map * 10 + direction;

        /// <summary>The two dialogues that finish the conversation <paramref name="start"/>, one for each option.</summary>
        public static long[] Endings(long start) => [start + FirstEnding, start + SecondEnding];

        /// <summary>The fields the merchant may walk, by MapConfig id: all lead from a Kafra, with monsters of level 30 at most.</summary>
        public static readonly long[] Maps = [10110, 10111, 10112, 10113, 10213, 10218, 10315, 10317, 10330, 10522];
        public static readonly string[] MapNames = ["普隆德拉东门", "普隆德拉南门", "普隆德拉西门", "普隆德拉北门", "斐扬南部", "斐扬东部",
            "吉芬郊野", "吉芬西门", "吉芬东门", "梦罗克南部"];

        /// <summary>The nine parts of a map, by <see cref="Direction"/>.</summary>
        public static readonly string[] Directions = ["西南", "正南", "东南", "正西", "中央", "正东", "西北", "正北", "东北"];

        /// <summary>Which ninth of the box a point lies in: +x is east and +z north.</summary>
        public static int Direction(float x, float z, float minX, float minZ, float maxX, float maxZ) =>
            Third(z, minZ, maxZ) * 3 + Third(x, minX, maxX);

        private static int Third(float value, float min, float max) =>
            max <= min ? 1 : Math.Max(0, Math.Min(2, (int)((value - min) / (max - min) * 3)));

        /// <summary>A row's text id (LanguageKV).</summary>
        public static long TextId(long dialogue, int row) => FirstText + (dialogue - FirstDialogue) * RowsPerDialogue + row;

        // ActionConfig ids: LC_InteractActions.StartDialogue, FinishDialogue and NPCInteractDialogue.
        private const string StartDialogue = "7", FinishDialogue = "17", InteractDialogue = "53";
        private const string ChatIcon = "npcdialog_icon_chat.png";

        /// <summary>The _iEXECAction of the NPCInteractConfig row that opens <paramref name="dialogue"/>; its id is the dialogue's.</summary>
        public static string[] OpenAction(long dialogue) => [InteractDialogue, Id(dialogue)];

        public static string Id(long dialogue) => dialogue.ToString(CultureInfo.InvariantCulture);

        /// <summary>Every conversation of the event by dialogue id.</summary>
        public static IReadOnlyDictionary<long, ScriptRow[]> Build()
        {
            var all = new Dictionary<long, ScriptRow[]>();
            AddOpening(all);
            AddLetters(all);
            AddEncounters(all);
            AddLateEncounters(all);
            AddFinale(all);
            AddClues(all);
            return all;
        }

        private static ScriptRow Say(int speaker, string text) => new(speaker, text);
        private static ScriptRow[] Say(int speaker, params string[] lines) => [.. lines.Select(line => Say(speaker, line))];

        /// <summary>A conversation with two options: its lines, then each option with its answer and the lines after both.
        /// The last line of either ending is the one that finishes it.</summary>
        private static void Branch(Dictionary<long, ScriptRow[]> all, long id, ScriptRow[] lines, (string Option, ScriptRow Answer) first,
            (string Option, ScriptRow Answer) second, params ScriptRow[] tail)
        {
            long[] endings = Endings(id);
            int speaker = lines[lines.Length - 1].Speaker;
            all.Add(id, [.. lines, new(speaker, first.Option, ChatIcon, StartDialogue, Id(endings[0])),
                new(speaker, second.Option, ChatIcon, StartDialogue, Id(endings[1]))]);
            all.Add(endings[0], Finishing(endings[0], [first.Answer, .. tail]));
            all.Add(endings[1], Finishing(endings[1], [second.Answer, .. tail]));
        }

        /// <summary>The rows with the finish action on the last: the client runs it when that line is closed, skipped to or not.</summary>
        private static ScriptRow[] Finishing(long id, ScriptRow[] rows)
        {
            var last = rows[rows.Length - 1];
            rows[rows.Length - 1] = new(last.Speaker, last.Text, "", FinishDialogue, Id(id));
            return rows;
        }

        private static void AddOpening(Dictionary<long, ScriptRow[]> all) => Branch(all, Opening,
            Say(Employee, "圣诞快乐，冒险者！卡普拉公司永远为您……唉，今天恐怕没办法提供最优质的服务了。",
                "今早邮筒里多了六封信。收信人写得清清楚楚，寄信人那一栏却是空的。",
                "六封信，六座城，可我得守在这里。您能替我跑一趟吗？"),
            ("交给我吧。", Say(Employee, "太好了！请收好，信封有点旧，别折到了。")),
            ("有报酬吗？", Say(Employee, "当然！每送到一封，都有卡普拉点数。公司这点预算还是有的。")),
            Say(Employee, "还有一件事。最近有位礼物商人总在野外迷路，每天都在不同的地方。",
                "您要是遇见他，请陪他说说话。圣诞节一个人赶路，怪冷清的。"));

        private static void Deliver(Dictionary<long, ScriptRow[]> all, int number, string[] lines, (string Option, string Answer) first,
            (string Option, string Answer) second, string last, string after)
        {
            int npc = Recipients[number - 1];
            Branch(all, Letter(number), Say(npc, lines), (first.Option, Say(npc, first.Answer)),
                (second.Option, Say(npc, second.Answer)), Say(npc, last));
            all.Add(LetterDone(number), [Say(npc, after)]);
        }

        private static void AddLetters(Dictionary<long, ScriptRow[]> all)
        {
            Deliver(all, 1, ["给我的信？孩子，你是不是送错了？已经很多年没人给我写信了。", "“谢谢您那年冬天的热汤。那是我喝过最暖和的一碗。”",
                    "热汤……我每年冬天都煮一大锅，谁路过都能喝。会是谁呢？"],
                ("您还记得他的样子吗？", "只记得有个小伙子，背着好大一个包，喝完还把碗洗干净了。"),
                ("现在还有汤吗？", "有！有！你坐下，我去给你盛。瘦成这样，怎么打魔物呀。"),
                "原来一碗汤，也能被人记这么久。", "汤还热着呢，再来一碗？");
            Deliver(all, 2, ["嘘，小声点。鱼要上钩了……啊，跑了。算了，反正今天也没钓到。", "信？“那天船开走了，是您陪我等到下一班。您说，晚一点到，也是到。”",
                    "哈哈，我是说过这话！那孩子错过了船，急得快哭了，说有好多东西要送。"],
                ("后来他赶上了吗？", "赶上了。他在船上冲我挥了好久的手，差点又掉进海里。"),
                ("您在这里等谁？", "等我儿子的船。晚一点到，也是到嘛。"),
                "这封信我得收好。等我儿子回来，念给他听。", "嘘，这次真的要上钩了。");
            Deliver(all, 3, ["站住！林子里不许生火……哦，是送信的。失礼了。", "“我在林子里迷路，是您举着灯找了我一整夜。对不起，我踩坏了您种的树苗。”",
                    "原来是他踩的！我还以为是波利干的，追着它们训了三天。"],
                ("您生气吗？", "早不气了。你看，那棵树苗后来自己长直了。"),
                ("波利好冤枉。", "咳……我待会儿就去给它们送几个苹果，当面道歉。"),
                "天黑以后，我还是会在林子边上留一盏灯。万一又有人迷路呢。", "波利们原谅我了。用了十二个苹果。");
            Deliver(all, 4, ["冰冻术的咒语是……是……别跟我说话！我马上就要第七次补考了！", "给我的？“你说过，考不过就再考一次。我每次想放弃的时候，都会想起你。”",
                    "居、居然有人因为我考不过，而受到了鼓舞？"],
                ("这很了不起。", "真的吗？那我……那我再背一遍！这次一定记得住！"),
                ("第七次一定行。", "不行也没关系，还有第八次。这可是我的名言！"),
                "等我考过了，要在圣诞夜让整个吉芬下一场雪。你一定要来看！", "别跟我说话！第八次了！");
            Deliver(all, 5, ["想看跳舞的话，等太阳下山再来吧。沙子烫脚。", "“那天台下只有我一个人，您还是跳完了整支舞。谢谢您没有停下来。”",
                    "……我记得那天。刮着沙暴，酒馆里空荡荡的，只有一个背着大包的客人。"],
                ("为什么没有停？", "有一个人在看，就是一场演出呀。"),
                ("他说了什么吗？", "什么也没说。只是一直鼓掌，鼓到手都红了。"),
                "今晚的最后一支舞，就跳给写信的人吧。", "今晚也有演出，记得来。");
            Deliver(all, 6, ["嘘！点点在睡觉。橘子和花花在打架。煤球……煤球又不见了！", "我也有信？我会念！“谢谢你把最后一颗糖分给我。你说，过节的时候每个人都要有糖吃。”",
                    "啊！是那个叔叔！他给别人都发了礼物，可他自己什么都没有！"],
                ("所以你把糖给了他？", "嗯！他说谢谢，然后眼睛就红了。大人好奇怪哦。"),
                ("是哪个叔叔？", "背着大包的叔叔呀！他说他是卖礼物的，可是他总是忘记收钱。"),
                "你要是见到他，告诉他我又攒了一颗糖。是给他的！", "煤球找到了！它在我的帽子里！");
        }

        private static void Meet(Dictionary<long, ScriptRow[]> all, int number, string[] lines, (string Option, string Answer) first,
            (string Option, string Answer) second, params string[] tail) =>
            Branch(all, Encounter(number), Say(Merchant, lines), (first.Option, Say(Merchant, first.Answer)),
                (second.Option, Say(Merchant, second.Answer)), Say(Merchant, tail));

        private static void AddEncounters(Dictionary<long, ScriptRow[]> all)
        {
            Meet(all, 1, ["啊，有人！太好了！请问，普隆德拉是往这边走吗？", "不是？怪不得，这棵树我已经看见第三遍了。"],
                ("你没有地图吗？", "有的！只是……拿来包礼物了。"),
                ("需要帮忙吗？", "陪我歇一会儿就好。一个人走久了，连说话都快忘了。"),
                "这点心意请收下。圣诞快乐，好心的冒险者！");
            Meet(all, 2, ["是你！我们又见面了。这次我没有迷路，我是在……考察地形。", "你看，这一袋是给孤儿的手套，这一袋是给守夜士兵的热茶。"],
                ("都是要卖的？", "本来是要卖的。可是一看到他们高兴的样子，就忘记收钱了。"),
                ("你的那一袋呢？", "我的？哈哈，我是送礼物的人呀，哪有送给自己的道理。"));
            Meet(all, 3, ["嘘，蹲下！那边有只波利，它从早上就一直跟着我。", "我想它是看上我包里的苹果了。那可是给斐扬护林员准备的。"],
                ("给它一个吧。", "你说得对，过节嘛。来，小家伙……它把整袋都拖走了！"),
                ("我帮你赶走它。", "不用不用！它跟着我，其实还挺热闹的。"));
            Meet(all, 4, ["你听说了吗？有人在到处送没有署名的信。", "咳，我就是随便问问。那些收到信的人……他们高兴吗？"],
                ("他们很高兴。", "是吗……那就好。那就太好了。"),
                ("你怎么这么关心？", "没、没有！今天的风好大呀，对吧？"));
        }

        private static void AddLateEncounters(Dictionary<long, ScriptRow[]> all)
        {
            Meet(all, 5, ["今天我们不赶路，坐下来看一会儿云吧。", "我小时候问过爸爸，为什么每年圣诞他都不在家。他说，因为别人的孩子也在等礼物。"],
                ("那你怪他吗？", "怪过。后来我背起了这个包，才知道它有多沉。"),
                ("所以你也成了礼物商人。", "是啊。现在轮到我不在家了。"));
            Meet(all, 6, ["手好冷……没关系，写字的时候搓一搓就暖了。", "啊！我是说，写账本！做生意的人当然要写账本！"],
                ("你的手上有墨水。", "这是……这是巧克力。对，巧克力。"),
                ("（假装没有听见）", "……你真是个温柔的人。"));
            Meet(all, 7, ["包快空了。你知道吗？每年到这个时候，我都有点舍不得。", "礼物送完了，灯也一盏一盏熄了。大家都回家了，路上又只剩我一个。"],
                ("今年不一样。", "……嗯。今年有你每天来找我。"),
                ("去普隆德拉坐坐吧。", "普隆德拉吗？我想想……听说那里有位奶奶，煮的汤很好喝。"));
            Meet(all, 8, ["最后一份了。猜猜是给谁的？", "是给你的！别的礼物我都包了两层，这份我包了三层。"],
                ("谢谢你。", "该说谢谢的是我。你找了我整整八次，我从来没有被人找过这么多次。"),
                ("我也有礼物给你。", "给我的？你、你等一下，风又大了……"));
            all.Add(MerchantMet, [Say(Merchant, "今天谢谢你陪我。明天我大概又会走到别的地方去。")]);
        }

        private static void AddFinale(Dictionary<long, ScriptRow[]> all)
        {
            Branch(all, Finale,
                [Say(Employee, "六封信都送到啦！不过，刚才我又收到了一封。这次收信人那一栏，写的是……"),
                    Say(Employee, "“写给那位背着大包的礼物商人。”"),
                    Say(Merchant, "我、我的？会不会是送错了？从来没有人给我写过信……")],
                ("打开看看吧。", Say(Merchant, "好……你能陪我一起看吗？")),
                ("那六封信是你写的吧？", Say(Merchant, "……被你发现了。我只是想，说一声谢谢，总不会太晚。")),
                Say(Grandmother, "“汤一直热着。下次来，不用洗碗。”"),
                Say(Grandfather, "“晚一点到，也是到。我儿子的船昨天靠岸了，我们都在等你来喝一杯。”"),
                Say(Ranger, "“树苗长得比我还高了。林子边的灯，是给你留的。”"),
                Say(Student, "“第七次没过。不过没关系，你知道的，还有第八次！”"),
                Say(Dancer, "“给你留了第一排的位子。”"),
                Say(Child, "“糖！我放在信封里了！不许哭！”"),
                Say(Merchant, "……"),
                Say(Merchant, "今天的风，真的好大啊。"),
                Say(Employee, "礼物商人先生，信封里还附了一张地图。大家说，请您不要再拿它包礼物了。"),
                Say(Merchant, "哈哈……谢谢。谢谢你们。冒险者，这是我最后的一点心意，请一定收下。"),
                Say(Merchant, "圣诞快乐。明年，请再来找我吧！"));
            all.Add(MerchantAfter, [Say(Merchant, "圣诞快乐。明年，请再来找我吧！")]);
        }

        private static string Highlight(string text) => "<color=#B75949>" + text + "</color>";

        private static void AddClues(Dictionary<long, ScriptRow[]> all)
        {
            all.Add(EmployeeMet, [Say(Employee, "您今天见过他啦？那就好。明天他又不知道会走到哪里去。")]);
            all.Add(Escort, Finishing(Escort, [Say(Employee, "好的，请站稳。卡普拉公司，使命必达！")]));
            all.Add(GoAlone, [Say(Employee, "那请带好火把，路上小心。")]);
            for (int left = 1; left <= Letters; left++)
                all.Add(LettersLeft(left), [Say(Employee, "还有 " + Highlight(Id(left)) + " 封信没有送到。不着急，慢慢来。")]);
            for (int map = 0; map < Maps.Length; map++)
                for (int direction = 0; direction < Directions.Length; direction++)
                {
                    string where = Highlight(MapNames[map]) + "的" + Highlight(Directions[direction]);
                    all.Add(Clue(map, direction, evening: false),
                        [Say(Employee, "有人看见礼物商人今天在" + where + "。他走得不快，您去那一带找找吧。")]);
                    all.Add(Clue(map, direction, evening: true),
                        [Say(Employee, "天都黑了，他还在" + where + "。要我送您过去吗？"),
                            new(Employee, "送我过去。", ChatIcon, StartDialogue, Id(Escort)),
                            new(Employee, "我自己找。", ChatIcon, StartDialogue, Id(GoAlone))]);
                }
        }
    }
}
