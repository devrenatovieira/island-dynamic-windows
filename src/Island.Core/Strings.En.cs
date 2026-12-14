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
