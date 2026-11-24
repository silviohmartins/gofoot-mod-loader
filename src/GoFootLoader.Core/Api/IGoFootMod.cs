namespace GoFootLoader.Api;

public interface IGoFootMod
{
    /// <summary>
    /// Chamado uma vez no ALC do jogo logo após o mod ser carregado.
    /// Atenção: pode rodar fora da thread principal do Godot (injeção via diagnóstico .NET);
    /// use <see cref="IModContext.RunOnMainThread"/> para qualquer chamada à API do Godot.
    /// </summary>
    void OnLoad(IModContext context);

    /// <summary>
    /// Opcional: chamado na thread principal quando a sessão alterna entre offline e online/remota.
    /// Para mods com <c>allowOnline=false</c>, o loader chama este método com <c>true</c> ANTES de remover
    /// todos os patches do <see cref="IModContext.Harmony"/>, e com <c>false</c> DEPOIS de reaplicá-los.
    /// Use para desfazer/refazer efeitos que não sejam patches Harmony (nós de UI, eventos, timers).
    /// </summary>
    void OnSessionModeChanged(IModContext context, bool onlineOrRemote) { }

    /// <summary>
    /// Opcional: chamado na thread principal do Godot quando GameManager._Ready concluir (ou imediatamente em hot-attach).
    /// </summary>
    void OnGameReady(IModContext context, GameManager gameManager) { }

    /// <summary>
    /// Opcional: chamado se o loader descarregar/desativar patches.
    /// </summary>
    void OnUnload() { }
}
