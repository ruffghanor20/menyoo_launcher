# Menyoo Universal Launcher — DX12 Overlay (PT-BR) + Larp v1.1.6 (AMD / NVIDIA / CNF)

Launcher gráfico portátil em C# (.NET Framework 4.8, nativo em qualquer Windows 10/11, zero dependências e sem janelas de CMD) para configurar e iniciar títulos compatíveis em modo *offline* com o overlay **Menyoo DX12 v3.1.0 (PT-BR)** e a camada de compatibilidade **Larp v1.1.6 (NVIDIA DLSS & AMD Radeon)** ou qualquer runtime externo (**CNF / Darner / VIctory**).

> **Download pronto para uso:** baixe o arquivo **`Menyoo_Universal_Launcher_v2.1.2_AMD_NVIDIA_CNF.zip`** na aba **[Releases](https://github.com/ruffghanor20/menyoo_launcher/releases/latest)**.

---

## Principais Recursos

* **Interface gráfica de 1 clique (sem CMD):** extraia o `.zip`, abra `Menyoo_Universal_Launcher.exe`, aponte para o executável `.exe` do seu título e clique em **INICIAR**.
* **Detecção real de hardware via DXGI (`IDXGIAdapter1`):**
  * Lê **VRAM dedicada real** (sem o limite de 4 GB do WMI), fabricante (`AMD` / `NVIDIA` / `Intel`), arquitetura (`RDNA 2/3/4`, `RTX 20/30/40/50`), RAM física, memória virtual (Pagefile), threads de CPU e `TdrDelay` do Windows.
  * Em **notebooks com 2 GPUs (integrada + dedicada)**, aplica automaticamente `GpuPreference=2` (Alto Desempenho) para evitar o erro `-1073740791`.
* **Adaptável para qualquer placa de vídeo (Auto-Configurar PC):**
  * **NVIDIA RTX:** seleciona `Larp v1.1.6 Stable` + **DLSS (`bin\dlss\`)** e exibe botão de 1 clique **`Heap NV (2048/1024M)`** (`nv-profile`) para evitar crash `-2005270523`.
  * **AMD RDNA 2 / 3 (RX 6000 / RX 7000):** seleciona `Larp v1.1.6-amd` + **`Wave32`** + **`FSR 3.1.6`** + `LARP_PIPELINE_WAIT_MS=0` (evita perda de shaders BRDF/LUT, tela preta e iluminação estourada/escura).
  * **AMD RDNA 4 (RX 9060 / RX 9070):** seleciona `Larp v1.1.6-amd` com **FSR 4 nativo** (opção `Auto-Exposure OFF` disponível como opcional).
  * **Outro Emulador (CNF / Darner / VIctory):** permite escolher qualquer `.exe` externo; o launcher copia automaticamente `dxgi.dll` + `menyooStuff\` (com backup `dxgi.dll.bak`) para o runtime escolhido.
* **Menyoo DX12 v3.1.0 pré-configurado em Português (PT-BR):**
  * Troca visual de tecla de abertura (`F8` padrão, sem conflitar com `F7` e `F10` do Larp) e idioma (`pt-BR`, `en`, `es-ES`, `fr-FR`).
* **Importação de Save de 1 clique (`Importar Save`):**
  * Detecta automaticamente saves já existentes de outras instalações (**Larp**, **VIctory**, **Darner**, **DexNom Runtime** ou pastas vizinhas) ordenados pela data real do arquivo mais recente, ou permite selecionar manualmente qualquer pasta de save/backup.
  * Exibe a data do save encontrado vs. o save atual do launcher e **avisa explicitamente** se o save atual for mais recente antes de substituir.
  * Faz **backup automático** (`saves_backup_<data>`) de qualquer save existente antes de importar e nunca altera nem apaga os arquivos da pasta de origem.
* **Ferramentas de 1 clique no launcher:** **Corrigir Timeout GPU (TDR 15s)**, **Heap NV**, **Importar Save**, **Abrir Logs** e **Limpar Cache** (preservando saves em `data\`).

---

## Como Usar (Release ZIP)

1. Baixe e extraia **`Menyoo_Universal_Launcher_v2.1.2_AMD_NVIDIA_CNF.zip`** em uma pasta (ex.: `C:\Menyoo_Launcher`).
2. Abra **`Menyoo_Universal_Launcher.exe`**.
3. Clique em **`Selecionar...`** e escolha o executável principal (`.exe`) na pasta do seu título.
4. *(Opcional — se você já tem um save)* Clique em **`Importar Save`** para trazer seu progresso de outro Larp / VIctory / Darner (com proteção de data e backup automático).
5. *(Opcional — NVIDIA)* Clique uma vez em **`Heap NV`** como Administrador.
6. Clique em **`▶ INICIAR`**. Na primeira abertura, aguarde a barra de compilação de shaders chegar a 100%.

### Atalhos

| Ação | Teclado | Controle (Xbox / PlayStation) |
| :--- | :--- | :--- |
| Abrir / Fechar Menyoo DX12 | `F8` *(configurável)* | `RB + Seta Esquerda` / `R1 + Seta Esquerda` |
| Navegar no menu | Setas / Numpad `8 2 4 6` | `D-Pad` |
| Selecionar / Voltar | `Enter` / `Backspace` | `A` / `B` · `✕` / `◯` |
| Teleporte ao Waypoint | `F6` | — |
| Menu do Larp (DLSS / FSR / Frame Gen / Exposição) | `F10` | — |
| Câmera em 1ª Pessoa (Larp) | `F7` | — |
| Tela Cheia (Borderless) | `Alt + Enter` | — |

---

## Como Compilar do Código-Fonte

Não precisa instalar Visual Studio nem SDK — usa o compilador `.NET Framework 4.x` já presente no Windows 10/11:

```powershell
.\build.ps1
```

---

## Aviso Legal e Créditos

Este repositório e o release são ferramentas genéricas de interface e configuração; **não contêm nenhum arquivo, executável, chave, asset ou dado proprietário de terceiros**. Utilize exclusivamente com arquivos que você possui legalmente, apenas em modo *offline*.

* **Menyoo DX12:** [joeplenty/menyoo-dx12](https://github.com/joeplenty/menyoo-dx12) (Licença MIT)
* **Larp (`v1.1.6` / `v1.1.6-amd`):** [gamingwithhomie/larp](https://github.com/gamingwithhomie/larp) (Licença GPL-3.0-or-later)
* **Launcher:** Licença GPL-3.0-or-later ([LICENSE](LICENSE))
