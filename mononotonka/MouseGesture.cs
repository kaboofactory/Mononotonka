namespace Mononotonka
{
    /// <summary>Tracks one physical button and whether its press began inside.</summary>
    internal struct MouseGesture
    {
        private bool _wasDown;
        private bool _scenePaused;
        private bool _cancelOnResume;
        public bool Held { get; private set; }
        public bool JustPressed { get; private set; }
        public bool JustReleased { get; private set; }
        public bool JustReleasedInside { get; private set; }
        public bool JustCanceled { get; private set; }

        /// <summary>押し始めた画面内でのみ操作を継続し、シーン中断時のキャンセルは復帰時に伝えます。</summary>
        public void Update(bool down, bool inside, bool active, bool scenePaused = false)
        {
            JustPressed = JustReleased = JustReleasedInside = JustCanceled = false;
            if (scenePaused != _scenePaused)
            {
                // メニューとシーンの間では押下を引き継ぎません。物理状態は維持し、押し直しを待ちます。
                _scenePaused = scenePaused;
                if (scenePaused)
                    _cancelOnResume = Held;
                else
                {
                    JustCanceled = _cancelOnResume;
                    _cancelOnResume = false;
                }
                Held = false;
            }

            if (!active)
            {
                JustCanceled |= Held;
                Held = false;
            }
            else if (Held && !down)
            {
                Held = false;
                JustReleased = true;
                JustReleasedInside = inside;
            }
            else if (!JustCanceled && down && !_wasDown && inside)
            {
                Held = JustPressed = true;
            }

            _wasDown = down;
        }

        public static int WheelDelta(bool inside, bool active, int current, int previous)
            => inside && active ? unchecked(current - previous) : 0;
    }
}
