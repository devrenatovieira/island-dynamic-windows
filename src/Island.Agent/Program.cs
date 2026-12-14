// SPDX-License-Identifier: GPL-3.0-or-later
// island-agent: everything lives in Island.Core.AgentCli; this only wires stdio.

using System.Text;
using Island.Core;

Console.InputEncoding = Encoding.UTF8;
Console.OutputEncoding = new UTF8Encoding(false);
return AgentCli.Run(args, Console.In, Console.Out, AgentPaths.Default);
