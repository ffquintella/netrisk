using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using GUIClient.UiTests.Infrastructure;
using MsBox.Avalonia;
using MsBox.Avalonia.Dto;
using MsBox.Avalonia.Enums;
using Xunit;

namespace GUIClient.UiTests.Layout;

/// <summary>
/// The geometry of the client's MsBox message boxes (every error box and every <c>ConfirmationDialog</c>)
/// under the app's theme, measured in a rendered box: each defect was a value the library's own styles
/// set winning over the theme, answered in <c>Styles/ComponentStyles.axaml</c>. The box first gets the
/// size a real window manager gives it (<see cref="UiHost.EnforceMinimumSize"/>), because the dead band
/// was the window's minimum size, which the OS enforces and the headless platform does not.
/// </summary>
public class MessageBoxLayoutTest
{
    /// <summary>The library's own spacing: 15px of padding round the box and a 15px row above the buttons.</summary>
    private const double LibrarySpacing = 15;

    /// <summary>
    /// The box from the risk-closing failure: two lines, an error icon, OK. The caption is centred in a
    /// button of the theme's height, and the window ends where its content does.
    /// </summary>
    [UiFact]
    public async Task TestAnErrorBoxIsAsTallAsItsContentWithTheCaptionCentredInAPrimaryButton()
    {
        var box = await ShowAsync("Erro", "Um erro ocorreu enquanto fechava o risco.\nError closing risk",
            Icon.Error, ButtonEnum.Ok);

        var ok = Assert.Single(VisibleButtons(box));
        AssertCaptionCentred(ok);
        Assert.Equal(ThemeButtonHeight(), ok.Bounds.Height, 0.5);
        AssertBrush("NrAccentPrimary", ok.Background);

        var content = Bottom(box, Message(box), IconOf(box));
        var buttonTop = Top(box, ok);
        Assert.True(buttonTop - content <= LibrarySpacing + 1,
            $"{buttonTop - content:0.#}px between the message/icon and the button row; the library's spacing is " +
            $"{LibrarySpacing}px, so the rest is dead space the window was stretched into.");
        Assert.True(box.Bounds.Height - Bottom(box, ok) <= LibrarySpacing + 1,
            $"{box.Bounds.Height - Bottom(box, ok):0.#}px of window below the button row.");

        // Shorter than the icon, the message is centred on it.
        var messageCentre = Top(box, Message(box)) + Message(box).Bounds.Height / 2;
        var iconCentre = Top(box, IconOf(box)) + IconOf(box).Bounds.Height / 2;
        Assert.Equal(iconCentre, messageCentre, 1.0);

        await UiMessageBoxes.AnswerAsync(box, "OK");
        UiHost.AssertClean();
    }

    /// <summary>The confirmation every delete goes through: Yes is the primary action, No the secondary, 10px apart.</summary>
    [UiFact]
    public async Task TestAYesNoConfirmationHasAPrimaryYesAndASecondaryNoTenApart()
    {
        var box = await ShowAsync("Aviso", "Tem certeza de que deseja reabrir o risco \"Perda de cópias de segurança\"?",
            Icon.Question, ButtonEnum.YesNo);

        var buttons = VisibleButtons(box);
        Assert.Equal(2, buttons.Count);
        var (yes, no) = (buttons[0], buttons[1]);
        Assert.True(yes.Classes.Contains("yes") && no.Classes.Contains("no"), "Yes is expected before No.");

        AssertBrush("NrAccentPrimary", yes.Background);
        AssertBrush("NrAccentNeutral", no.Background);
        foreach (var button in buttons)
        {
            AssertCaptionCentred(button);
            Assert.Equal(ThemeButtonHeight(), button.Bounds.Height, 0.5);
        }

        Assert.Equal(10, Left(box, no) - (Left(box, yes) + yes.Bounds.Width), 0.5);
        Assert.True(Top(box, yes) - Bottom(box, Message(box), IconOf(box)) <= LibrarySpacing + 1,
            "Dead space between the question and the buttons.");

        await UiMessageBoxes.AnswerAsync(box, "No");
        UiHost.AssertClean();
    }

    /// <summary>
    /// A long message wraps inside the box's 600px limit, starts level with the top of the icon (taller
    /// than the icon, it decides the row) and is still the library's selectable text box.
    /// </summary>
    [UiFact]
    public async Task TestALongMessageWrapsWithinTheBoxAndStartsLevelWithTheIcon()
    {
        var text = string.Concat(Enumerable.Repeat(
            "Não foi possível concluir a operação porque o servidor recusou a requisição. ", 5)).Trim();
        var box = await ShowAsync("Erro", text, Icon.Error, ButtonEnum.Ok);

        var message = Assert.IsType<TextBox>(Message(box));
        Assert.Equal(text, message.Text);
        Assert.True(box.Bounds.Width <= 600 + 0.5, $"The box is {box.Bounds.Width}px wide; the library caps it at 600.");
        Assert.True(message.Bounds.Height > IconOf(box).Bounds.Height, "The long message did not wrap onto several lines.");
        Assert.Equal(Top(box, IconOf(box)), Top(box, message), 1.0);
        Assert.True(Top(box, VisibleButtons(box)[0]) - Bottom(box, message) <= LibrarySpacing + 1,
            "Dead space between the message and the buttons.");

        await UiMessageBoxes.AnswerAsync(box, "OK");
        UiHost.AssertClean();
    }

    private static async Task<Window> ShowAsync(string title, string message, Icon icon, ButtonEnum buttons)
    {
        _ = MessageBoxManager.GetMessageBoxStandard(new MessageBoxStandardParams
        {
            ContentTitle = title,
            ContentMessage = message,
            Icon = icon,
            ButtonDefinitions = buttons,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        }).ShowAsync();

        var box = await UiMessageBoxes.WaitForAsync($"the \"{title}\" message box");
        UiHost.EnforceMinimumSize(box);
        return box;
    }

    /// <summary>
    /// The caption's text line — not its layout box, which the library stretched to the button's height
    /// while the line was drawn at its top — sits on the button's vertical centre.
    /// </summary>
    private static void AssertCaptionCentred(Button button)
    {
        var caption = button.GetVisualDescendants().OfType<TextBlock>().Single(t => !string.IsNullOrEmpty(t.Text));
        var lineTop = caption.TranslatePoint(new Point(0, caption.Padding.Top), button)!.Value.Y;
        var lineCentre = lineTop + caption.TextLayout.Height / 2;

        Assert.True(Math.Abs(lineCentre - button.Bounds.Height / 2) <= 2,
            $"The \"{caption.Text}\" caption's line is centred at {lineCentre:0.#}px in a {button.Bounds.Height:0.#}px " +
            "button: it is not vertically centred.");
    }

    private static void AssertBrush(string token, IBrush? actual)
    {
        Assert.True(Application.Current!.TryGetResource(token, ThemeVariant.Dark, out var expected), $"No {token} resource.");
        Assert.Equal(((ISolidColorBrush)expected!).Color, Assert.IsAssignableFrom<ISolidColorBrush>(actual).Color);
    }

    /// <summary>The theme's labelled-button height, which a <c>Button.dialog1</c> in the client's own dialogs gets.</summary>
    private static double ThemeButtonHeight()
    {
        Assert.True(Application.Current!.TryGetResource("ButtonDefaultHeight", ThemeVariant.Dark, out var height),
            "Semi no longer defines ButtonDefaultHeight; ComponentStyles.axaml sizes the message box buttons with it.");
        return Convert.ToDouble(height);
    }

    private static Control Message(Window box) => box.Find<TextBox>(t => t.Name == "ContentTextBox");

    private static Control IconOf(Window box) => box.Find<Image>(i => i.IsEffectivelyVisible);

    private static List<Button> VisibleButtons(Window box) =>
        box.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b.Classes.Contains("button"))
            .OrderBy(b => Left(box, b)).ToList();

    private static double Top(Window box, Visual v) => v.TranslatePoint(default, box)!.Value.Y;

    private static double Left(Window box, Visual v) => v.TranslatePoint(default, box)!.Value.X;

    private static double Bottom(Window box, params Visual[] visuals) => visuals.Max(v => Top(box, v) + v.Bounds.Height);
}
