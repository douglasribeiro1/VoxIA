namespace VoxIA
{
    /// <summary>
    /// Version: versão mostrada para quem usa (a mesma no Windows, no Mac e no Android). Suba aqui,
    /// em mac/VERSION e no versionName do android/app/build.gradle a cada versão nova.
    /// Build: número interno do build. O GitHub Actions troca o 0 pelo número da compilação (ver build-windows.yml);
    /// a busca de atualizações compara com o version-windows.json publicado. 0 = compilado à mão,
    /// e aí não há busca automática de atualizações.
    /// </summary>
    public static class BuildInfo
    {
        public const string Version = "1.13.0";
        public const int Build = 0;
    }
}
