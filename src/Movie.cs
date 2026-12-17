using System;
using System.IO;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

partial class Picker
{
    NativeMovie player;
    VideoSurface surface;
    MediaElement systemPlayer;
    Grid screen, timeline;
    readonly DispatcherTimer clock = new DispatcherTimer();
    string clipPath;
    double duration, position;
    bool muted = true, playing, atEnd;
    int rate = 1;
    readonly double[] rates =
    {
        0.5,
        1,
        1.5,
        2,
        3
    };
    DateTime started;
    void SetupMovie()
    {
        screen = Get<Grid>("Screen");
        timeline = Get<Grid>("Timeline");
        surface = new VideoSurface
        {
            Focusable = false
        };
        screen.Children.Add(surface);
        clock.Interval = TimeSpan.FromMilliseconds(100);
        clock.Tick += delegate
        {
            PlaybackTick();
        };
        On("Play", TogglePlay);
        On("Minus5", () => Jump(-5));
        On("Plus5", () => Jump(5));
        On("Speed", () => ChangeSpeed(1));
        On("Sound", Mute);
        timeline.MouseLeftButtonDown += (s, e) =>
        {
            if (ready)
            {
                timeline.CaptureMouse();
                Scrub(e.GetPosition(timeline).X, false);
            }
        };
        timeline.MouseMove += (s, e) =>
        {
            if (timeline.IsMouseCaptured)
                Scrub(e.GetPosition(timeline).X, false);
        };
        timeline.MouseLeftButtonUp += (s, e) =>
        {
            if (timeline.IsMouseCaptured)
            {
                timeline.ReleaseMouseCapture();
                Scrub(e.GetPosition(timeline).X, true);
            }
        };
        timeline.SizeChanged += delegate
        {
            UpdateTimeline(position);
        };
    }

    void StopClip()
    {
        clock.Stop();
        if (systemPlayer != null)
        {
            var old = systemPlayer;
            systemPlayer = null;
            old.Close();
            screen.Children.Remove(old);
        }

        if (player != null && clipPath != null)
            player.Cmd("stop");
        if (timeline.IsMouseCaptured)
            timeline.ReleaseMouseCapture();
        screen.Visibility = Visibility.Hidden;
        Clips.Drop(clipPath);
        clipPath = null;
        playing = false;
        atEnd = false;
        duration = position = 0;
        UpdateTimeline(0);
        Get<Grid>("Transport").IsEnabled = false;
        B("Play").Content = "\uE768";
    }

    void PlayError(string msg)
    {
        StopClip();
        ready = false;
        Empty("暂时无法播放这个视频", msg, "重新连接");
        UpdateButtons();
    }

    void StartClip(MediaItem p, int id)
    {
        lib.Job(() =>
        {
            if (Clips.Closing || id != version)
                return;
            string path = null;
            try
            {
                path = Clips.TempFile();
                int previous = -1;
                Clips.Transfer(p, path, false, n =>
                {
                    if (id != version || Clips.Closing)
                        return false;
                    int percent = (int)(n * 100 / Math.Max(1, p.Size));
                    if (percent >= previous + 3)
                    {
                        previous = percent;
                        lib.Post(() =>
                        {
                            if (id == version)
                                T("Message").Text = "正在读取视频   " + percent + "%";
                        });
                    }

                    return true;
                });
                if (Clips.Closing || id != version)
                {
                    Clips.Drop(path);
                    return;
                }

                lib.Post(() =>
                {
                    if (Clips.Closing || id != version)
                    {
                        Clips.Drop(path);
                        return;
                    }

                    try
                    {
                        clipPath = path;
                        if (player == null && NativeMovie.Available())
                        {
                            try
                            {
                                player = new NativeMovie(surface.Handle);
                            }
                            catch
                            {
                                player = null;
                            }
                        }

                        if (player == null)
                            StartSystem(path, id);
                        else
                        {
                            surface.Visibility = Visibility.Visible;
                            player.Start(path);
                        }

                        ApplyOptions();
                        started = DateTime.UtcNow;
                        T("Message").Text = "正在打开视频…";
                        clock.Start();
                    }
                    catch (Exception ex)
                    {
                        PlayError(ex.Message);
                    }
                });
            }
            catch (Exception ex)
            {
                Clips.Drop(path);
                lib.Post(() =>
                {
                    if (version == id && !Clips.Closing)
                        PlayError("请保持 USB 连接后重试。\n" + ex.Message);
                });
            }
        });
    }

    void StartSystem(string path, int id)
    {
        surface.Visibility = Visibility.Collapsed;
        var media = new MediaElement
        {
            LoadedBehavior = MediaState.Manual,
            UnloadedBehavior = MediaState.Manual,
            IsMuted = muted,
            Stretch = Stretch.Uniform
        };
        systemPlayer = media;
        screen.Children.Add(media);
        media.MediaOpened += delegate
        {
            if (id != version || systemPlayer != media)
                return;
            if (!media.NaturalDuration.HasTimeSpan || media.NaturalVideoWidth == 0)
            {
                PlayError("Windows 未能解码该视频。可安装对应解码器或使用 libmpv。");
                return;
            }

            duration = media.NaturalDuration.TimeSpan.TotalSeconds;
            media.SpeedRatio = rates[rate];
            playing = true;
            ShowPlayback(media.NaturalVideoWidth, media.NaturalVideoHeight);
        };
        media.MediaEnded += delegate
        {
            if (systemPlayer == media)
            {
                atEnd = true;
                playing = false;
            }
        };
        media.MediaFailed += delegate
        {
            if (systemPlayer == media)
                PlayError("Windows 无法播放该格式。请检查解码器或使用 libmpv。");
        };
        media.Source = new Uri(path);
        media.Play();
    }

    void ShowPlayback(int w, int h)
    {
        Current.Seconds = (int)duration;
        T("Specs").Text = w + " × " + h + "    " + (Current.Size / 1048576.0).ToString("0.0") + " MB";
        Show("Empty", false);
        if (!choosing)
            screen.Visibility = Visibility.Visible;
        Get<Grid>("Transport").IsEnabled = true;
        ready = true;
        UpdateButtons();
        Pump();
    }

    void ApplyOptions()
    {
        B("Sound").Content = muted ? "开启声音" : "静音";
        B("Speed").Content = rates[rate].ToString(CultureInfo.InvariantCulture) + "×";
        if (systemPlayer != null)
        {
            systemPlayer.IsMuted = muted;
            systemPlayer.SpeedRatio = rates[rate];
        }

        if (player == null)
            return;
        player.Cmd("set mute " + (muted ? "yes" : "no"));
        player.Cmd("set speed " + rates[rate].ToString(CultureInfo.InvariantCulture));
    }

    void PlaybackTick()
    {
        if (clipPath == null || board || Current == null || !video)
            return;
        if (systemPlayer != null)
        {
            if (!ready)
            {
                if ((DateTime.UtcNow - started).TotalSeconds > 15)
                    PlayError("Windows 播放超时，请检查视频编码支持。");
                return;
            }

            position = atEnd ? duration : systemPlayer.Position.TotalSeconds;
            B("Play").Content = atEnd ? "\uE72C" : playing ? "\uE769" : "\uE768";
            if (!timeline.IsMouseCaptured)
                UpdateTimeline(position);
            return;
        }

        if (player == null)
            return;
        if (!ready)
        {
            if (player.Number("duration") <= 0 || !player.Flag("vo-configured") || player.Number("dwidth") < 1)
            {
                if ((DateTime.UtcNow - started).TotalSeconds > 12)
                    PlayError("无法解码这个视频，请尝试重新连接或切换到下一个。");
                return;
            }

            duration = player.Number("duration");
            Current.Seconds = (int)duration;
            int w = (int)player.Number("dwidth"), h = (int)player.Number("dheight");
            if (player.Number("video-params/rotate") % 180 != 0)
            {
                int a = w;
                w = h;
                h = a;
            }

            ShowPlayback(w, h);
        }

        atEnd = player.Flag("eof-reached");
        playing = !player.Flag("pause") && !atEnd;
        B("Play").Content = atEnd ? "\uE72C" : playing ? "\uE769" : "\uE768";
        position = atEnd ? duration : player.Number("time-pos");
        if (!timeline.IsMouseCaptured)
            UpdateTimeline(position);
    }

    void UpdateTimeline(double sec)
    {
        var ratio = duration <= 0 ? 0 : Math.Max(0, Math.Min(1, sec / duration));
        T("Elapsed").Text = Clips.Stamp(sec);
        T("Total").Text = Clips.Stamp(duration);
        Get<Border>("Played").Width = ratio * timeline.ActualWidth;
        Get<FrameworkElement>("Knob").Margin = new Thickness(ratio * Math.Max(0, timeline.ActualWidth - 13), 0, 0, 0);
    }

    void TogglePlay()
    {
        if (!ready || board || !video)
            return;
        if (systemPlayer != null)
        {
            if (atEnd)
            {
                systemPlayer.Position = TimeSpan.Zero;
                atEnd = false;
            }

            if (playing)
                systemPlayer.Pause();
            else
                systemPlayer.Play();
            playing = !playing;
            PlaybackTick();
            return;
        }

        if (player == null)
            return;
        if (atEnd)
        {
            player.Cmd("seek 0 absolute+exact");
            player.Cmd("set pause no");
        }
        else
            player.Cmd("cycle pause");
        PlaybackTick();
    }

    void Scrub(double x, bool commit)
    {
        if (!ready || board)
            return;
        double sec = Math.Min(duration, Math.Max(0, x / Math.Max(1, timeline.ActualWidth) * duration));
        UpdateTimeline(sec);
        if (commit)
            SeekTime(sec);
    }

    void SeekTime(double sec)
    {
        if (!ready || board || !video)
            return;
        sec = Math.Max(0, Math.Min(duration - .03, sec));
        if (systemPlayer != null)
        {
            systemPlayer.Position = TimeSpan.FromSeconds(sec);
            if (atEnd)
            {
                atEnd = false;
                playing = true;
                systemPlayer.Play();
            }

            return;
        }

        if (player == null)
            return;
        player.Cmd("seek " + sec.ToString("F3", CultureInfo.InvariantCulture) + " absolute+exact");
        if (atEnd)
            player.Cmd("set pause no");
    }

    void Jump(int delta)
    {
        SeekTime(position + delta);
    }

    void Mute()
    {
        muted = !muted;
        ApplyOptions();
    }

    void ChangeSpeed(int direction)
    {
        rate = (rate + rates.Length + direction) % rates.Length;
        ApplyOptions();
    }
}
