SinglePrompt is a PowerShell module that clears the previous prompt on command acceptance and implements Windows Terminal [shell integration](https://learn.microsoft.com/en-us/windows/terminal/tutorials/shell-integration).

### Installing

The minimum PowerShell version required is 7.2.0.  
Upgrade your PSReadLine before running SinglePrompt:
~~~PowerShell
Install-Module PSReadLine -Repository PSGallery -Scope CurrentUser -Force -RequiredVersion 2.4.5
Install-Module SinglePrompt
~~~
Now restart your shell.

### Running

Import the module and call the Cmdlet `Install-SinglePrompt` *after* any modifications you might have made to the prompt:
~~~PowerShell
Import-Module SinglePrompt && Install-SinglePrompt
~~~

If your prompt uses more than 1 line, set how many rows with `Set-SinglePromptOptions -PromptRows <n>`.
If you came from [NewShellServer](https://github.com/HenriquedoVal/new_shellserver), set PromptRows to 3:
~~~PowerShell
Set-SinglePromptOptions -PromptRows 3
~~~

To disable shell integration, run:
~~~PowerShell
Set-SinglePromptOptions -UseOSC $false
~~~
