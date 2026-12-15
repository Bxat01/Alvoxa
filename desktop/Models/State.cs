using System.Collections.Generic;

namespace Alvoxa
{
    /// <summary>
    /// One server reference (id + name), as it appears inside an account.
    /// </summary>
    public sealed class GuildRef
    {
        public string Id;
        public string Name;
        /// <summary>The server's icon hash, or "" when it has none.</summary>
        public string Icon = "";

        public static List<GuildRef> Read(Dictionary<string, object> map, string key)
        {
            var outList = new List<GuildRef>();
            var items = Json.Arr(map, key);
            if (items == null)
            {
                return outList;
            }
            foreach (var raw in items)
            {
                var one = Json.Obj(raw);
                if (one == null)
                {
                    continue;
                }
                var ref2 = new GuildRef
                {
                    Id = Json.Get(one, "id"),
                    Name = Json.Get(one, "name"),
                    Icon = Json.Get(one, "icon")
                };
                if (ref2.Id.Length > 0)
                {
                    outList.Add(ref2);
                }
            }
            return outList;
        }
    }

    /// <summary>How one account is doing, as reported by the engine.</summary>
    public sealed class AccountState
    {
        public string Id;
        public string Name;
        public string Status;          // offline | connecting | online | error
        public bool LoggedIn;
        public string Tag;
        public string UserId;
        public string Error;
        public string Note;
        public string AvatarHash;
        public bool AutoRejoin;
        public bool Ghost;
        public bool InVoice;
        public string VoiceGuildId;
        public string VoiceChannelId;
        public string VoiceChannelName;
        public int VoiceMembers;
        public bool SelfMute;
        public bool SelfDeaf;
        public bool Playing;
        public List<GuildRef> Guilds = new List<GuildRef>();

        public static AccountState Read(Dictionary<string, object> map)
        {
            if (map == null)
            {
                return null;
            }
            var voice = Json.Obj(map, "voice");
            var account = new AccountState
            {
                Id = Json.Get(map, "id"),
                Name = Json.Get(map, "name"),
                Status = Json.Get(map, "status", "offline"),
                LoggedIn = Json.GetFlag(map, "logged_in"),
                Tag = Json.Get(map, "tag"),
                UserId = Json.Get(map, "user_id"),
                Error = Json.Get(map, "error"),
                Note = Json.Get(map, "note"),
                AvatarHash = Json.Get(map, "avatar"),
                AutoRejoin = Json.GetFlag(map, "auto_rejoin"),
                Ghost = Json.GetFlag(map, "ghost"),
                InVoice = Json.GetFlag(map, "in_voice"),
                VoiceChannelName = voice == null ? "" : Json.Get(voice, "channel_name"),
                VoiceGuildId = voice == null ? "" : Json.Get(voice, "guild_id"),
                VoiceChannelId = voice == null ? "" : Json.Get(voice, "channel_id"),
                VoiceMembers = voice == null ? 0 : Json.GetInt(voice, "member_count"),
                SelfMute = voice != null && Json.GetFlag(voice, "self_mute"),
                SelfDeaf = voice != null && Json.GetFlag(voice, "self_deaf"),
                Playing = voice != null && Json.GetFlag(voice, "playing"),
                Guilds = GuildRef.Read(map, "guilds")
            };
            if (account.Guilds.Count == 0)
            {
                account.Guilds = GuildRef.Read(map, "servers");
            }
            return account;
        }
    }

    /// <summary>The song, where it is and how loud.</summary>
    public sealed class PlaybackState
    {
        public string Path;
        public string Name;
        public string Thumbnail;
        public string Artist;
        public string Album;
        public double Position;
        public double Duration;
        public bool Running;
        public double Volume;
        public double Boost;
        public bool Loop;
        public int Playing;
        public string PlaylistStatus = "";
        public string PlaylistTitle = "";
        public string PlaylistCurrent = "";
        public string PlaylistError = "";
        public int PlaylistCount;
        public int PlaylistDownloaded;
        public bool PlaylistLoop;
        public string PlaylistUrl = "";

        public static PlaybackState Read(Dictionary<string, object> map)
        {
            var state = new PlaybackState();
            if (map == null)
            {
                return state;
            }
            state.Path = Json.Get(map, "path");
            state.Name = Json.Get(map, "name");
            state.Thumbnail = Json.Get(map, "thumbnail");
            state.Artist = Json.Get(map, "artist");
            state.Album = Json.Get(map, "album");
            state.Position = Json.GetNum(map, "position");
            state.Duration = Json.GetNum(map, "duration");
            state.Running = Json.GetFlag(map, "running");
            // Playback reports multipliers: 1.0 is 100%. The sliders in the
            // window work in percent, so the conversion happens there.
            state.Volume = Json.GetNum(map, "volume", 1.0);
            state.Boost = Json.GetNum(map, "boost", 1.0);
            state.Loop = Json.GetFlag(map, "loop");
            state.Playing = Json.GetInt(map, "playing");
            var playlist = Json.Obj(map, "playlist");
            if (playlist != null)
            {
                state.PlaylistStatus = Json.Get(playlist, "status");
                state.PlaylistTitle = Json.Get(playlist, "title");
                state.PlaylistCurrent = Json.Get(playlist, "current");
                state.PlaylistError = Json.Get(playlist, "error");
                state.PlaylistCount = Json.GetInt(playlist, "count");
                state.PlaylistDownloaded = Json.GetInt(playlist, "downloaded");
                state.PlaylistLoop = Json.GetFlag(playlist, "loop");
                state.PlaylistUrl = Json.Get(playlist, "url");
            }
            return state;
        }
    }

    /// <summary>One member heard over the live-listen channel.</summary>
    public sealed class MemberState
    {
        public string Id;
        public string Avatar;
        public string Name;
        public string Note;
        public bool Self;
        public bool Talking;
        public bool ServerMuted;
        public bool SelfMuted;
        public bool LocalMuted;
        public bool Friend;

        public static MemberState Read(Dictionary<string, object> map)
        {
            if (map == null)
            {
                return null;
            }
            var member = new MemberState
            {
                Id = Json.Get(map, "id"),
                Avatar = Json.Get(map, "avatar"),
                Name = Json.Get(map, "name"),
                Note = Json.Get(map, "note"),
                Self = Json.GetFlag(map, "self"),
                Talking = Json.GetFlag(map, "talking"),
                ServerMuted = Json.GetFlag(map, "server_muted"),
                SelfMuted = Json.GetFlag(map, "self_muted"),
                LocalMuted = Json.GetFlag(map, "local_muted"),
                Friend = Json.GetFlag(map, "friend")
            };
            return member.Id.Length > 0 || member.Name.Length > 0 ? member : null;
        }
    }

    /// <summary>Everything the live-listen panel needs.</summary>
    public sealed class ListenState
    {
        public bool Available;
        public string Error;
        public bool Active;
        public bool Attaching;
        public string AccountId;
        public string AccountName;
        public string GuildId;
        public string ChannelId;
        public string ChannelName;
        public int MemberCount;
        public double Volume = 100.0;
        public double Boost = 100.0;
        public string Message;
        public bool Recording;
        public string RecordFile;
        public int Meter;
        public bool SpeakerOk;
        public string SpeakerError;
        public int Packets;
        public int Decoded;
        public int Speakers;
        public double Idle = -1.0;
        public int DaveFail;
        public int DecryptFail;
        public int DecodeFail;
        public int Muted;
        public int Rebinds;
        public List<MemberState> Members = new List<MemberState>();

        public static ListenState Read(Dictionary<string, object> map)
        {
            var state = new ListenState();
            if (map == null)
            {
                return state;
            }
            state.Available = Json.GetFlag(map, "available");
            state.Error = Json.Get(map, "error", Json.Get(map, "listen_error"));
            state.Active = Json.GetFlag(map, "active");
            state.Attaching = Json.GetFlag(map, "attaching");
            state.AccountId = Json.Get(map, "account_id");
            state.AccountName = Json.Get(map, "account_name");
            state.GuildId = Json.Get(map, "guild_id");
            state.ChannelId = Json.Get(map, "channel_id");
            state.ChannelName = Json.Get(map, "channel_name");
            state.MemberCount = Json.GetInt(map, "member_count");
            state.Volume = Json.GetNum(map, "volume", 100.0);
            state.Boost = Json.GetNum(map, "boost", 100.0);
            state.Message = Json.Get(map, "message");
            state.Recording = Json.GetFlag(map, "recording");
            state.RecordFile = Json.Get(map, "record_file");
            state.Meter = Json.GetInt(map, "meter");
            state.SpeakerOk = Json.GetFlag(map, "speaker_ok", true);
            state.SpeakerError = Json.Get(map, "speaker_error");

            var stats = Json.Obj(map, "stats");
            if (stats != null)
            {
                state.Packets = Json.GetInt(stats, "packets");
                state.Decoded = Json.GetInt(stats, "decoded");
                state.Speakers = Json.GetInt(stats, "speakers");
                state.Idle = Json.GetNum(stats, "idle", -1.0);
                state.DaveFail = Json.GetInt(stats, "dave_fail");
                state.DecryptFail = Json.GetInt(stats, "decrypt_fail");
                state.DecodeFail = Json.GetInt(stats, "decode_fail");
                state.Muted = Json.GetInt(stats, "muted");
                state.Rebinds = Json.GetInt(stats, "rebinds");
            }

            var members = Json.Arr(map, "members");
            if (members != null)
            {
                foreach (var raw in members)
                {
                    var member = MemberState.Read(Json.Obj(raw));
                    if (member != null)
                    {
                        state.Members.Add(member);
                    }
                }
            }
            return state;
        }
    }

    /// <summary>One reaction sitting under a message.</summary>
    public sealed class ReactionState
    {
        public string Emoji = "";
        public string Markup = "";
        public string EmojiId = "";
        public bool Animated;
        public int Count;
        public bool Me;

        /// <summary>True when this is a server emoji rather than a character.</summary>
        public bool Custom
        {
            get { return EmojiId.Length > 0; }
        }

        public static ReactionState Read(Dictionary<string, object> map)
        {
            if (map == null)
            {
                return null;
            }
            var emoji = Json.Get(map, "emoji");
            var name = Json.Get(map, "emoji_name");
            var markup = Json.Get(map, "markup");
            var id = Json.Get(map, "emoji_id");
            var animated = Json.GetFlag(map, "animated");
            if (markup.Length == 0 && id.Length > 0)
            {
                // Old engine payloads carried only the name; rebuild the
                // markup so EmojiText can still fetch the real picture.
                markup = "<" + (animated ? "a" : "") + ":" +
                         (name.Length > 0 ? name : emoji) + ":" + id + ">";
            }
            return new ReactionState
            {
                Emoji = emoji,
                Markup = markup.Length > 0 ? markup : emoji,
                EmojiId = id,
                Animated = animated,
                Count = Json.GetInt(map, "count"),
                Me = Json.GetFlag(map, "me")
            };
        }
    }

    /// <summary>One file attached to a message.</summary>
    public sealed class AttachmentState
    {
        public string Name = "";
        public string Url = "";
        public string Kind = "file";   // image | video | audio | file
        public long Size;

        public static AttachmentState Read(Dictionary<string, object> map)
        {
            if (map == null)
            {
                return null;
            }
            var url = Json.Get(map, "url");
            if (url.Length == 0)
            {
                return null;
            }
            return new AttachmentState
            {
                Name = Json.Get(map, "name"),
                Url = url,
                Kind = Json.Get(map, "kind", "file"),
                Size = (long)Json.GetNum(map, "size")
            };
        }

        /// <summary>1024 -> 1 KB, so a file's size fits a line.</summary>
        public string SizeText
        {
            get
            {
                if (Size < 1024)
                {
                    return Size + " B";
                }
                if (Size < 1024 * 1024)
                {
                    return (Size / 1024) + " KB";
                }
                return (Size / (1024.0 * 1024.0)).ToString("0.0") + " MB";
            }
        }
    }

    /// <summary>One person sitting in a voice channel.</summary>
    public sealed class VoiceMemberState
    {
        public string Id = "";
        public string Name = "";
        public string AvatarHash = "";
        public bool Mute;
        public bool Deaf;
        public bool SelfMute;
        public bool SelfDeaf;

        public static VoiceMemberState Read(Dictionary<string, object> map)
        {
            if (map == null)
            {
                return null;
            }
            var member = new VoiceMemberState
            {
                Id = Json.Get(map, "id"),
                Name = Json.Get(map, "name"),
                AvatarHash = Json.Get(map, "avatar"),
                Mute = Json.GetFlag(map, "mute"),
                Deaf = Json.GetFlag(map, "deaf"),
                SelfMute = Json.GetFlag(map, "self_mute"),
                SelfDeaf = Json.GetFlag(map, "self_deaf")
            };
            return member.Id.Length > 0 || member.Name.Length > 0 ? member : null;
        }
    }

    /// <summary>One message, flattened.</summary>
    public sealed class ChatMessageState
    {
        public string Id = "";
        public string AuthorId = "";
        public string Author = "";
        public string AuthorAvatar = "";
        public bool Self;
        public string Content = "";
        public string At = "";
        public bool System;
        public bool Edited;
        public string ReplyToId = "";
        public string ReplyAuthor = "";
        public string ReplyContent = "";
        public int Attachments;
        public List<AttachmentState> Files = new List<AttachmentState>();
        public List<ReactionState> Reactions = new List<ReactionState>();

        public static ChatMessageState Read(Dictionary<string, object> map)
        {
            if (map == null)
            {
                return null;
            }
            var message = new ChatMessageState
            {
                Id = Json.Get(map, "id"),
                AuthorId = Json.Get(map, "author_id"),
                Author = Json.Get(map, "author"),
                AuthorAvatar = Json.Get(map, "author_avatar"),
                Self = Json.GetFlag(map, "self"),
                Content = Json.Get(map, "content"),
                At = Json.Get(map, "at"),
                System = Json.GetFlag(map, "system"),
                Edited = Json.GetFlag(map, "edited"),
                ReplyToId = Json.Get(map, "reply_to_id"),
                ReplyAuthor = Json.Get(map, "reply_author"),
                ReplyContent = Json.Get(map, "reply_content"),
                Attachments = Json.GetInt(map, "attachments")
            };
            var files = Json.Arr(map, "files");
            if (files != null)
            {
                foreach (var raw in files)
                {
                    var file = AttachmentState.Read(Json.Obj(raw));
                    if (file != null)
                    {
                        message.Files.Add(file);
                    }
                }
            }
            var reactions = Json.Arr(map, "reactions");
            if (reactions != null)
            {
                foreach (var raw in reactions)
                {
                    var reaction = ReactionState.Read(Json.Obj(raw));
                    if (reaction != null)
                    {
                        message.Reactions.Add(reaction);
                    }
                }
            }
            return message.Id.Length > 0 ? message : null;
        }
    }

    /// <summary>The one channel the Mini Discord page has open.</summary>
    public sealed class ChatState
    {
        public string AccountId = "";
        public string GuildId = "";
        public string GuildName = "";
        public string ChannelId = "";
        public string ChannelName = "";
        public bool Open;
        public bool Loading;
        public string Error = "";
        public double UploadLimit;
        public List<ChatMessageState> Messages = new List<ChatMessageState>();

        public static ChatState Read(Dictionary<string, object> map)
        {
            var state = new ChatState();
            if (map == null)
            {
                return state;
            }
            state.AccountId = Json.Get(map, "account_id");
            state.GuildId = Json.Get(map, "guild_id");
            state.GuildName = Json.Get(map, "guild_name");
            state.ChannelId = Json.Get(map, "channel_id");
            state.ChannelName = Json.Get(map, "channel_name");
            state.Open = Json.GetFlag(map, "open");
            state.Loading = Json.GetFlag(map, "loading");
            state.Error = Json.Get(map, "error");
            state.UploadLimit = Json.GetNum(map, "upload_limit");

            var messages = Json.Arr(map, "messages");
            if (messages != null)
            {
                foreach (var raw in messages)
                {
                    var message = ChatMessageState.Read(Json.Obj(raw));
                    if (message != null)
                    {
                        state.Messages.Add(message);
                    }
                }
            }
            return state;
        }
    }

    /// <summary>A CAPTCHA Discord is waiting on.</summary>
    public sealed class CaptchaState
    {
        public int Pending;
        public string Id = "";
        public string AccountId = "";
        public string AccountName = "";
        public string UserId = "";
        public string AvatarHash = "";
        public string Service = "";
        public string SiteKey = "";
        public string RqData = "";
        public string RqToken = "";
        public bool Invisible;
        public string Status = "";
        public string Message = "";

        public static CaptchaState Read(Dictionary<string, object> map)
        {
            var state = new CaptchaState();
            if (map == null)
            {
                return state;
            }
            state.Pending = Json.GetInt(map, "pending");
            var request = Json.Obj(map, "request");
            if (request == null)
            {
                return state;
            }
            state.Id = Json.Get(request, "id");
            state.AccountId = Json.Get(request, "account_id");
            state.AccountName = Json.Get(request, "account_name");
            state.UserId = Json.Get(request, "account_user_id");
            state.AvatarHash = Json.Get(request, "account_avatar");
            state.Service = Json.Get(request, "service");
            state.SiteKey = Json.Get(request, "sitekey");
            state.RqData = Json.Get(request, "rqdata");
            state.RqToken = Json.Get(request, "rqtoken");
            state.Invisible = Json.GetFlag(request, "invisible");
            state.Status = Json.Get(request, "status");
            state.Message = Json.Get(request, "message");
            return state;
        }
    }

    /// <summary>
    /// The full snapshot the engine pushes on every change. Nothing here is
    /// ever written back - commands are separate and explicit.
    /// </summary>
    public sealed class EngineState
    {
        public string Version = "";
        public string Name = "";
        public string Tagline = "";
        public string UptimeText = "";
        public string AccountsFile = "";
        public Dictionary<string, object> Capabilities = new Dictionary<string, object>();
        public List<AccountState> Accounts = new List<AccountState>();
        public PlaybackState Playback = new PlaybackState();
        public ListenState Listen = new ListenState();
        public ChatState Chat = new ChatState();
        public CaptchaState Captcha = new CaptchaState();
        public Dictionary<string, object> FollowMe = new Dictionary<string, object>();
        public List<GuildRef> Guilds = new List<GuildRef>();

        public AccountState FindAccount(string id)
        {
            foreach (var account in Accounts)
            {
                if (account.Id == id)
                {
                    return account;
                }
            }
            return null;
        }

        public static EngineState Read(Dictionary<string, object> map)
        {
            var state = new EngineState();
            if (map == null)
            {
                return state;
            }
            state.Version = Json.Get(map, "version");
            state.Name = Json.Get(map, "name");
            state.Tagline = Json.Get(map, "tagline");
            state.UptimeText = FormatUptime(Json.GetNum(map, "uptime"));
            state.AccountsFile = Json.Get(map, "accounts_file");
            state.Capabilities = Json.Obj(map, "capabilities") ?? new Dictionary<string, object>();

            var accounts = Json.Arr(map, "accounts");
            if (accounts != null)
            {
                foreach (var raw in accounts)
                {
                    var account = AccountState.Read(Json.Obj(raw));
                    if (account != null && account.Id.Length > 0)
                    {
                        state.Accounts.Add(account);
                    }
                }
            }

            state.Playback = PlaybackState.Read(Json.Obj(map, "playback"));
            state.Listen = ListenState.Read(Json.Obj(map, "listen"));
            state.Chat = ChatState.Read(Json.Obj(map, "chat"));
            state.Captcha = CaptchaState.Read(Json.Obj(map, "captcha"));
            state.FollowMe = Json.Obj(map, "follow_me")
                ?? new Dictionary<string, object>();

            var guilds = Json.Arr(map, "guilds");
            if (guilds != null)
            {
                foreach (var raw in guilds)
                {
                    var one = Json.Obj(raw);
                    if (one == null)
                    {
                        continue;
                    }
                    var ref2 = new GuildRef
                    {
                        Id = Json.Get(one, "id"),
                        Name = Json.Get(one, "name"),
                        // Without this every server in the window keeps its
                        // coloured initials instead of its real picture.
                        Icon = Json.Get(one, "icon")
                    };
                    if (ref2.Id.Length > 0)
                    {
                        state.Guilds.Add(ref2);
                    }
                }
            }
            return state;
        }

        private static string FormatUptime(double seconds)
        {
            if (seconds < 1.0)
            {
                return "0:00";
            }
            var span = System.TimeSpan.FromSeconds(seconds);
            if (span.TotalHours >= 1.0)
            {
                return string.Format("{0}:{1:00}:{2:00}", (int)span.TotalHours, span.Minutes, span.Seconds);
            }
            return string.Format("{0}:{1:00}", span.Minutes, span.Seconds);
        }
    }
}
