// SPDX-License-Identifier: GPL-3.0-or-later
// English for every Portuguese string the island shows. Keep the keys exactly
// as written in the code; LTests checks that each key is used somewhere.

namespace Island.Core;

public static partial class L
{
    static readonly Dictionary<string, string> En = new()
    {
        // tray and app
        ["Ilha Dinâmica"] = "Dynamic Island",
        ["Personalizar Ilha"] = "Customize Island",
        ["Iniciar com o Windows"] = "Start with Windows",
        ["Sair"] = "Quit",
        ["A Ilha Dinâmica já está aberta"] = "Dynamic Island is already running",

        // tabs
        ["Início"] = "Home",

        // home
        ["Olá, {name}"] = "Hi, {name}",
        ["Olá"] = "Hi",
        ["Nada acontecendo agora"] = "Nothing going on right now",
        ["Nota rápida"] = "Quick note",
        ["Escreva algo para lembrar…"] = "Write something to remember…",

        // music
        ["Música"] = "Music",
        ["Posição da música"] = "Song position",
        ["Aleatório"] = "Shuffle",
        ["Anterior"] = "Previous",
        ["Tocar ou pausar"] = "Play or pause",
        ["Próxima"] = "Next",
        ["Repetir"] = "Repeat",
        ["Abrir player"] = "Open player",
        ["Nada tocando"] = "Nothing playing",
        ["Toque algo no Spotify, no navegador ou em outro player"] = "Play something in Spotify, a browser or another player",
        ["Funciona com qualquer player que aparece no controle de mídia do Windows: Spotify, navegador, VLC, Media Player…"] = "Works with any player shown in the Windows media controls: Spotify, a browser, VLC, Media Player…",
        ["Mostrar música na ilha"] = "Show music on the island",
        ["Avisar quando a música muda"] = "Tell me when the song changes",
        ["Tingir a ilha com a cor da capa"] = "Tint the island with the cover colour",
        ["Brilho em volta da ilha"] = "Glow around the island",

        // settings window
        ["Geral"] = "General",
        ["Aparência"] = "Appearance",
        ["Seu nome"] = "Your name",
        ["Idioma"] = "Language",
        ["Automático"] = "Automatic",
        ["Português"] = "Portuguese",
        ["Inglês"] = "English",
        ["Tela"] = "Screen",
        ["Distância do topo (px)"] = "Distance from the top (px)",
        ["Esconder em tela cheia"] = "Hide in full screen",
        ["Em repouso"] = "At rest",
        ["Relógio"] = "Clock",
        ["Relógio e data"] = "Clock and date",
        ["Vazia"] = "Empty",
        ["Relógio de 24 horas"] = "24-hour clock",
        ["Tema"] = "Theme",
        ["Clássico"] = "Classic",
        ["Vidro"] = "Glass",
        ["Contorno brilhante"] = "Glowing outline",
        ["Minimalista"] = "Minimal",
        ["Movimento"] = "Motion",
        ["Suave"] = "Smooth",
        ["Normal"] = "Normal",
        ["Rápido"] = "Snappy",
        ["Seguir \"Efeitos de animação\" do Windows"] = "Follow Windows \"Animation effects\"",
        ["Crescer ao passar o mouse"] = "Grow on hover",
        ["Fechar"] = "Close",
    };

    internal static IReadOnlyDictionary<string, string> EnglishTable => En;
}
