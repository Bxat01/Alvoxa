namespace Alvoxa
{
    /// <summary>
    /// A page in the shell. The window keeps a list of these and hands each
    /// one every state snapshot the engine pushes.
    ///
    /// An interface rather than a base class on purpose: a WPF page's root
    /// element has to be the same type as its code-behind, so a shared base
    /// class would mean writing &lt;local:PageBase&gt; in every view.
    /// </summary>
    public interface IPage
    {
        /// <summary>Called on the UI thread with every state snapshot.</summary>
        void Refresh(EngineState state);
    }
}
