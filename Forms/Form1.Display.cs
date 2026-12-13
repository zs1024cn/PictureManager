//Forms\Form1.Display.cs
using CefSharp;
using LibVLCSharp.Shared;
using OpenCvSharp;
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PictureManager
{
    public partial class Form1
    {
        // 显示相关方法（从 Form1.cs 移入）
        private async void ShowPicture()
        {
            var currentPos = Cursor.Position;
            if (currentPos != _lastCursorPos)
            {
                _lastCursorPos = currentPos;
                FileUtility.ShowCursor();
                _lastMouseMoveTime = DateTime.Now;
            }
            else if ((DateTime.Now - _lastMouseMoveTime).TotalSeconds > 1)
            {
                FileUtility.HideCursor();
            }

            if (this.dg1.CurrentRow == null)
            {
                if (this.dg1.Rows.Count > 0)
                    return;  // 还有行，只是排序中短暂为 null，等待下次正常调用
                else
                {
                    ClearPicture();
                    return;
                }
            }
            int r = this.dg1.CurrentRow.Index;
            if (this.dg1.Rows[r].Cells["Name"].Value == null) return;

            string sFileName = this.dg1.Rows[r].Cells["Name"].Value.ToString();
            toolStripStatusLabelNo.Text = (r + 1).ToString() + "/" + this.dg1.Rows.Count.ToString();
            if (this.sCurrentFileName == sFileName) return;

            this.sCurrentFileName = sFileName;
            this.toolStripStatusLabelPictureMode.Font = new System.Drawing.Font("Microsoft YaHei UI", 10.5F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point, ((byte)(134)));
            this.toolStripStatusLabelSize.BackColor = this.toolStripStatusLabelPictureMode.BackColor;
            this.toolStripStatusLabelFileName.BackColor = this.toolStripStatusLabelPictureMode.BackColor;
            this.labelDBRecords.Text = $"DB:{_myDb._DeletedRegistryCount}/{_myDb._RegistryCount}+{_deletedMetaList.Count}";

            if (!File.Exists(sFileName))
            {
                ClearPicture();
                return;
            }

            dCurrentVideoPlayTime = DateTime.Now;

            // ========== 取消上一个视频的等待任务 ==========
            _videoLoadCts?.Cancel();
            _videoLoadCts?.Dispose();
            _videoLoadCts = new CancellationTokenSource();
            var token = _videoLoadCts.Token;
            // =============================================

            // ========== 懒加载当前行的点赞数据 ==========
            _fingerprintCache.TryGetValue(sFileName, out string existingMeta);

            if (string.IsNullOrEmpty(existingMeta))
            {
                // ★ 读指纹改异步，避免 UI 线程同步读磁盘卡死
                existingMeta = await Task.Run(() => GetFileFingerprintCached(sFileName));

                // ★ 异步返回后，检查当前行是否还是原来那行（用户可能已切换）
                if (dg1.CurrentRow == null || dg1.CurrentRow.Index != r) return;

                if (!string.IsNullOrEmpty(existingMeta) && _fileMeta.TryGetValue(existingMeta, out FileMeta meta))
                {
                    this.dg1.Rows[r].Cells["heart"].Value = meta.Heart;
                    this.dg1.Rows[r].Cells["break"].Value = meta.Break;
                }
            }
            // =============================================

            try
            {
                toolStripStatusLabelTrack.Text = "";
                toolStripStatusLabelVolume.Text = "";

                string sFileExt = Path.GetExtension(sFileName);

                // 判断是否是视频格式
                bool isVideo = FileUtility.IsVideoFile(sFileExt);
                // 判断是否是图片格式
                bool isImage = FileUtility.IsImageFile(sFileExt);
                // 判断是否是小说格式
                bool isText = FileUtility.IsTextFile(sFileExt);

                if (sFileName.Length < 80)
                    this.toolStripStatusLabelFileName.Text = sFileName;
                else
                    this.toolStripStatusLabelFileName.Text = sFileName.Substring(0, 40) + "..." + sFileName.Substring(sFileName.Length - 37);
                if (this.toolStripStatusLabelFileName.Text.Length < (isVideo? 70:100))
                    this.toolStripStatusLabelFileName.Font = new System.Drawing.Font("Microsoft YaHei UI", 15.75F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point, ((byte)(134)));
                else
                    this.toolStripStatusLabelFileName.Font = new System.Drawing.Font("Microsoft YaHei UI", 10.5F, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point, ((byte)(134)));

                if (isVideo)
                {
                    _picLoadWatch.Stop();
                    _awaitingRender = false;
                    // ★ 先显示控件（句柄可能还没建，但 Visible 会触发布局）
                    videoView1.Visible = true;
                    trackBar1.Visible = true;
                    chromBrowser.Visible = false;

                    // ★ 记录待播文件
                    _pendingVideoFile = sFileName;

                    // ★ 句柄已就绪 → 直接播；否则挂事件等
                    if (videoView1.IsHandleCreated)
                    {
                        PlayPendingVideo();
                    }
                    else
                    {
                        videoView1.HandleCreated -= VideoView_HandleCreated;
                        videoView1.HandleCreated += VideoView_HandleCreated;
                    }
                    FileInfo fi2 = new FileInfo(sFileName);
                    toolStripStatusLabelSize.Text = FileUtility.FormatFileSize(fi2.Length);
                    return;   // ★ 其余逻辑在 PlayPendingVideo 里
                }
                else if (isImage)
                {
                    _picLoadWatch.Restart();
                    _awaitingRender = false;
                    timer1.Stop();
                    SaveCurrentVideoProgress();
                    _currentVideoFingerprint = null;

                    videoView1.Visible = false;
                    trackBar1.Visible = false;
                    chromBrowser.Visible = true;

                    // 关键修复：如果播放器已经处于 Ended 状态，勿操作
                    if (_mediaPlayer != null && _mediaPlayer.State != VLCState.Ended)
                    {
                        try { _mediaPlayer?.Stop(); } catch { }
                        videoView1.MediaPlayer = null;
                    }
                    // 如果状态是 Ended，绝对不要去碰 Volume，甚至不要 Pause，直接忽略即可

                    string html = "";
                    int maxWidth = this.Width - this.chromBrowser.Left - 20;
                    int maxHeight = this.Height - this.chromBrowser.Top - 50;

                    string mode = _PictureMode;
                    int vw = maxWidth;
                    int vh = maxHeight;
                    int ratio = _PictureSizeRatio;

                    if (mode == "H")
                    {
                        // 先显示黑色遮罩，后台转完再替换
                        chromBrowser.LoadHtml("<html><body style='background:#000'></body></html>", "about:blank");

                        html = await Task.Run(() => FileUtility.GenerateImageHtmlWithBase64(sFileName, vw, vh, ratio));
                        if (sCurrentFileName != sFileName) return;
                    }
                    else if (mode == "M")
                    {
                        byte[] data = await Task.Run(() => File.ReadAllBytes(sFileName));
                        if (sCurrentFileName != sFileName) return;

                        // 检测 HEIC
                        if (data.Length > 12 && data[4] == 0x66 && data[5] == 0x74 && data[6] == 0x79 && data[7] == 0x70)
                        {
                            html = "<html><body style='background:#000;color:#fff;font-size:24px;text-align:center;padding-top:100px'>HEIC 格式不支持直接显示<br/>请用画图打开后另存为 JPG</body></html>";
                        }
                        else
                        {
                            string mime = FileUtility.GetMimeType(Path.GetExtension(sFileName).ToLower());
                            html = await Task.Run(() => FileUtility.GenerateImageHtmlWithScaledBase64(data, mime, vw, vh, ratio));
                            if (sCurrentFileName != sFileName) return;
                        }
                    }
                    else
                    {
                        // S：直接用 file:// 方式加载
                        html = FileUtility.GenerateImageHtml_Simple(sFileName, vw, vh, ratio);

                        // ★ 诊断：记录 S 模式生成的 HTML（含 src 地址）
                        try
                        {
                            //AppLog.Write("cef", "[S] file=" + sFileName + "  htmlLen=" + html.Length);
                            //AppLog.Write("cef", "[S] html=" + html.Replace("\r", " ").Replace("\n", " "));
                        }
                        catch { }
                    }

                    if (sCurrentFileName != sFileName) return;
                    _awaitingRender = true;
                    chromBrowser.LoadHtml(html, "file:///");
                }
                else if (isText)
                {
                    _picLoadWatch.Restart();
                    _awaitingRender = false;
                    timer1.Stop();
                    try { _mediaPlayer?.Stop(); } catch { }
                    videoView1.MediaPlayer = null;

                    videoView1.Visible = false;
                    trackBar1.Visible = false;
                    chromBrowser.Visible = true;

                    if (sFileExt == ".txt")
                    {
                        string html = FileUtility.GenerateTextHtml(sFileName);
                        chromBrowser.LoadHtml(html, "file:///");
                    }
                    else // .html 或 .htm
                    {
                        chromBrowser.Load(sFileName);
                    }
                    _awaitingRender = true;
                    // 恢复阅读进度（延迟等页面加载完成）
                    _ = Task.Delay(300, token).ContinueWith(_ =>
                    {
                        if (token.IsCancellationRequested) return;
                        BeginInvoke(new Action(() => RestoreTextScrollProgress()));
                    }, token, TaskContinuationOptions.NotOnCanceled, TaskScheduler.Default);
                }
                else
                {
                    timer1.Stop();
                    try { _mediaPlayer?.Stop(); } catch { }
                    videoView1.MediaPlayer = null;

                    // 完全解绑，让 VLC 停止渲染和声音
                    videoView1.MediaPlayer = null;
                    chromBrowser.Visible = false;
                    videoView1.Visible = false;
                    trackBar1.Visible = false;
                }

                FileInfo fi = new FileInfo(sFileName);
                _lastFileSizeText = FileUtility.FormatFileSize(fi.Length);
                //toolStripStatusLabelSize.Text = _lastFileSizeText;
            }
            catch (OperationCanceledException)
            {
                // 任务被取消，正常退出
            }
            catch (Exception ex)
            {
                Debug.WriteLine("=== ShowPicture 异常 ===");
                Debug.WriteLine("文件: " + sFileName);
                Debug.WriteLine(ex.Message);
                Debug.WriteLine(new StackTrace(1, true).ToString());  // 跳过当前帧
                MessageBox.Show(ex.Message);

            }
            _lastShowPictureTime = DateTime.Now;
        }
        private void ChromBrowser_LoadingStateChanged(object sender, CefSharp.LoadingStateChangedEventArgs e)
        {
            if (e.IsLoading || !_awaitingRender) return;
            _awaitingRender = false;
            _picLoadWatch.Stop();
            long ms = _picLoadWatch.ElapsedMilliseconds;
            string sizeText = _lastFileSizeText;
            BeginInvoke(new Action(() =>
            {
                toolStripStatusLabelSize.Text = $"{sizeText} ({ms}ms)";
            }));
        }
        private void VideoView_HandleCreated(object sender, EventArgs e)
        {
            videoView1.HandleCreated -= VideoView_HandleCreated;
            if (!string.IsNullOrEmpty(_pendingVideoFile))
                PlayPendingVideo();
        }

        private void PlayPendingVideo()
        {
            _videoStepSeconds = 5.0;
            _lastStepKeyTime = DateTime.MinValue;

            string file = _pendingVideoFile;
            _pendingVideoFile = null;
            if (string.IsNullOrEmpty(file)) return;

            // ★ VLC 还没就绪，等它
            if (!_libVLCReady)
            {
                _ = Task.Run(async () =>
                {
                    while (!_libVLCReady) await Task.Delay(100);
                    BeginInvoke(new Action(() => PlayPendingVideo()));
                });
                _pendingVideoFile = file;   // 放回，等就绪后重试
                return;
            }

            // ★ 串行化：拿锁 → 如果正在播就先停 → 再赋 MediaPlayer
            bool gotGate = false;
            try
            {
                gotGate = Monitor.TryEnter(_vlcGate, 2000);
                if (!gotGate)
                {
                    AppLog.Write("vlc", "[PlayPendingVideo] 拿不到 _vlcGate，跳过: " + file);
                    return;
                }

                try
                {
                    if (_mediaPlayer.IsPlaying || _mediaPlayer.State == VLCState.Playing)
                    {
                        var sw = Stopwatch.StartNew();
                        _mediaPlayer.Stop();
                        sw.Stop();
                        if (sw.ElapsedMilliseconds > 300)
                            AppLog.Write("vlc", "[PlayPendingVideo] 切换前 Stop 耗时 " + sw.ElapsedMilliseconds + "ms");
                    }
                }
                catch (Exception ex)
                {
                    AppLog.Write("vlc", "[PlayPendingVideo] 切换前 Stop 异常: " + ex.Message);
                }

                videoView1.MediaPlayer = _mediaPlayer;
                Thread.Sleep(20);
            }
            finally
            {
                if (gotGate) Monitor.Exit(_vlcGate);
            }

            timer1.Stop();
            trackBar1.Value = 0;

            _currentVideoFingerprint = GetFileFingerprintCached(file);
            _lastSavedProgressMs = -1;

            double savedProgress = 0;
            if (_fileMeta.TryGetValue(_currentVideoFingerprint, out FileMeta meta) && meta.Progress.HasValue)
                savedProgress = meta.Progress.Value;

            var media = new Media(_libVLC, file, FromType.FromPath);

            // ★ 只做最基础的检查：正在停止 / 控件不可见时不播；不再检查 VLC 状态（会误杀正常播放）
            if (_isStoppingVideo || !videoView1.Visible)
            {
                AppLog.Write("vlc", "[PlayPendingVideo] 跳过播放: _isStoppingVideo=" + _isStoppingVideo
                    + " visible=" + videoView1.Visible + "  file=" + file);
                try { media?.Dispose(); } catch { }
                return;
            }

            bool gotPlay = false;
            try
            {
                gotPlay = Monitor.TryEnter(_vlcGate, 2000);
                if (!gotPlay)
                {
                    AppLog.Write("vlc", "[PlayPendingVideo] Play 前拿不到锁，放弃: " + file);
                    try { media?.Dispose(); } catch { }
                    return;
                }

                Debug.WriteLine($"[PlayPendingVideo] Play 前, state={_mediaPlayer.State}");

                var sw = Stopwatch.StartNew();
                _mediaPlayer.Play(media);
                sw.Stop();

                if (sw.ElapsedMilliseconds > 1000)
                    AppLog.Write("vlc", "[PlayPendingVideo] Play 耗时 " + sw.ElapsedMilliseconds + "ms");
            }
            catch (Exception ex)
            {
                AppLog.Write("vlc", "[PlayPendingVideo] Play 异常: " + ex.Message);
                try { media?.Dispose(); } catch { }
                return;
            }
            finally
            {
                if (gotPlay) Monitor.Exit(_vlcGate);
            }

            // 音量恢复
            _ = Task.Run(async () =>
            {
                try
                {
                    int waitCount = 0;
                    while (!_mediaPlayer.IsPlaying && waitCount < 60)
                    {
                        await Task.Delay(50);
                        waitCount++;
                    }
                    if (_mediaPlayer.IsPlaying)
                        _mediaPlayer.Volume = iVideoVolume;
                }
                catch { }
            });

            // 进度恢复
            if (savedProgress > 0)
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        int waitCount = 0;
                        while ((_mediaPlayer.Length <= 0 || !_mediaPlayer.IsPlaying) && waitCount < 100)
                        {
                            await Task.Delay(100);
                            waitCount++;
                        }
                        if (_mediaPlayer.Length <= 0 || !_mediaPlayer.IsPlaying) return;

                        long totalLength = _mediaPlayer.Length;
                        if (savedProgress < totalLength)
                        {
                            float position = (float)(savedProgress / totalLength);
                            _mediaPlayer.Position = position;
                            BeginInvoke(new Action(() =>
                            {
                                try { trackBar1.Value = (int)(position * trackBar1.Maximum); } catch { }
                            }));
                        }
                    }
                    catch { }
                });
            }
        }
        /// <summary>
        /// 事件驱动的 UI 更新（BeginInvoke 回 UI 线程调用）
        /// </summary>
        private void UpdateVideoUi()
        {
            if (_cachedVideoLength <= 0) return;
            if (_mediaPlayer == null || !videoView1.Visible) return;

            double progress = _cachedVideoPosition;
            if (progress > 1) progress = 1;

            int newVal = (int)(progress * trackBar1.Maximum);
            if (newVal >= trackBar1.Maximum) newVal = trackBar1.Maximum - 1;
            trackBar1.Value = newVal;

            int isec = (int)(_cachedVideoLength / 1000);
            TimeSpan timeprogress = TimeSpan.FromSeconds(progress * isec);
            TimeSpan timeTotal = TimeSpan.FromSeconds(isec);
            toolStripStatusLabelTrack.Text = timeprogress.ToString(@"hh\:mm\:ss") + "/" + timeTotal.ToString(@"hh\:mm\:ss");
            toolStripStatusLabelVolume.Text = "Vol:" + iVideoVolume.ToString();

            if (dg1.CurrentRow != null)
            {
                var sizeObj = dg1.CurrentRow.Cells["Size"].Value;
                if (sizeObj != null && sizeObj != DBNull.Value)
                    toolStripStatusLabelSize.Text = FileUtility.FormatFileSize(Convert.ToInt64(sizeObj));
            }
        }

        /// <summary>
        /// 用 VLC 事件里的 Time 保存进度（不读 _mediaPlayer）
        /// </summary>
        private void SaveCurrentVideoProgressByTime(long timeMs)
        {
            if (string.IsNullOrEmpty(_currentVideoFingerprint)) return;
            if (timeMs < 3000) return;
            if (!_fileMeta.TryGetValue(_currentVideoFingerprint, out FileMeta meta))
            {
                meta = new FileMeta();
                _fileMeta[_currentVideoFingerprint] = meta;
            }
            meta.Progress = timeMs;
        }
        private void ClearPicture()
        {
            chromBrowser.LoadHtml("<html><body style='background:#000'></body></html>", "about:blank");
            videoView1.Visible = false;
            trackBar1.Visible = false;
            toolStripStatusLabelNo.Text = "";
            toolStripStatusLabelSize.Text = "";
        }
        private void SaveCurrentVideoProgress()
        {
            if (!string.IsNullOrEmpty(_currentVideoFingerprint) && _mediaPlayer != null)
            {
                // 等待 Length 可用
                if (_mediaPlayer.Length <= 0)
                {
                    // 如果 Length 还没准备好，直接返回，等下次 timer 保存
                    return;
                }

                double progressSeconds = _mediaPlayer.Position * _mediaPlayer.Length;

                // 播放少于 3 秒不保存
                if (progressSeconds < 3000)
                {
                    return;
                }

                if (!_fileMeta.TryGetValue(_currentVideoFingerprint, out FileMeta meta))
                {
                    meta = new FileMeta();
                    _fileMeta[_currentVideoFingerprint] = meta;
                }
                meta.Progress = progressSeconds;

                Debug.Write($"保存进度: {_currentVideoFingerprint} -> {progressSeconds}s");
            }
        }
        /// <summary>
        /// 判断当前文件是否为文本文件
        /// </summary>
        private bool IsCurrentFileText()
        {
            if (dg1.CurrentRow == null) return false;
            string sFileName = dg1.Rows[dg1.CurrentRow.Index].Cells["Name"].Value?.ToString();
            if (string.IsNullOrEmpty(sFileName)) return false;

            string ext = Path.GetExtension(sFileName);
            return FileUtility.IsTextFile(ext);// ext == ".txt" || ext == ".html" || ext == ".htm";
        }
        /// <summary>
        /// 保存文本阅读进度
        /// </summary>
        private void SaveTextScrollProgress(double scrollRatio)
        {
            if (dg1.CurrentRow == null) return;
            string filePath = dg1.CurrentRow.Cells["Name"].Value?.ToString();
            if (string.IsNullOrEmpty(filePath)) return;

            string fingerprint = GetFileFingerprintCached(filePath);

            if (!_fileMeta.TryGetValue(fingerprint, out FileMeta meta))
            {
                meta = new FileMeta();
                _fileMeta[fingerprint] = meta;
            }

            meta.TextScroll = Math.Min(1.0, Math.Max(0, scrollRatio));
        }
        /// <summary>
        /// 恢复文本阅读进度
        /// </summary>
        private void RestoreTextScrollProgress()
        {
            if (dg1.CurrentRow == null) return;
            string filePath = dg1.CurrentRow.Cells["Name"].Value?.ToString();
            if (string.IsNullOrEmpty(filePath)) return;

            string fingerprint = GetFileFingerprintCached(filePath);

            if (_fileMeta.TryGetValue(fingerprint, out FileMeta meta) && meta.TextScroll.HasValue)
            {
                double ratio = meta.TextScroll.Value;
                if (ratio > 0)
                {
                    chromBrowser.ExecuteScriptAsync($@"
                (function() {{
                    var scrollHeight = document.documentElement.scrollHeight || document.body.scrollHeight;
                    var clientHeight = document.documentElement.clientHeight || document.body.clientHeight;
                    var target = {ratio.ToString("F4")} * (scrollHeight - clientHeight);
                    window.scrollTo(0, target);
                }})();
            ");
                }
            }
        }
        private void SaveTextPages()
        {
            // 保存滚动进度
            chromBrowser.EvaluateScriptAsync(@"
        (function() {
            var scrollTop = document.documentElement.scrollTop || document.body.scrollTop;
            var scrollHeight = document.documentElement.scrollHeight || document.body.scrollHeight;
            var clientHeight = document.documentElement.clientHeight || document.body.clientHeight;
            if (scrollHeight > clientHeight) {
                return scrollTop / (scrollHeight - clientHeight);
            }
            return 0;
        })();
    ").ContinueWith(task =>
            {
                if (!task.IsFaulted && task.Result?.Result != null)
                {
                    double scrollRatio = Convert.ToDouble(task.Result.Result);
                    SaveTextScrollProgress(scrollRatio);
                }
            });

        }

        private void timer1_Tick(object sender, EventArgs e)
        {
            
        }
        private void trackBar1_MouseDown(object sender, MouseEventArgs e)
        {
            _isSeeking = true;

            if (e.Button != MouseButtons.Left) return;
            if (_mediaPlayer == null || _mediaPlayer.Length <= 0) return;

            const int pad = 10;                                  // 滑块半宽的粗略值
            int span = Math.Max(1, trackBar1.Width - pad * 2);
            double ratio = (e.X - pad) / (double)span;
            if (ratio < 0) ratio = 0;
            if (ratio > 1) ratio = 1;

            _mediaPlayer.Position = (float)ratio;
            trackBar1.Value = (int)Math.Round(ratio * (trackBar1.Maximum - 1));
        }

        private void trackBar1_Scroll(object sender, EventArgs e)
        {
            if (_mediaPlayer != null && _mediaPlayer.Length > 0)
            {
                double newPosition = (double)trackBar1.Value / trackBar1.Maximum;
                _mediaPlayer.Position = (float)newPosition;  // 跳转到指定位置
            }
        }

        private void trackBar1_MouseUp(object sender, MouseEventArgs e)
        {
            _isSeeking = false;
        }

    }
}