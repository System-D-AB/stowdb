using System;
using Microsoft.AspNetCore.Html;

namespace Stow.Explorer.Rendering;

/// <summary>
/// Provides inline GitHub Octicon SVGs formatted for Primer CSS.
/// </summary>
public static class Octicons
{
    private const string SvgPrefix = "<svg class=\"octicon\" xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 16 16\" width=\"16\" height=\"16\" fill=\"currentColor\" aria-hidden=\"true\">";
    private const string SvgSuffix = "</svg>";

    public static IHtmlContent Database(int size = 16) => Raw(
        $"<svg class=\"octicon\" xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 16 16\" width=\"{size}\" height=\"{size}\" fill=\"currentColor\" aria-hidden=\"true\">" +
        "<path d=\"M1 3.5c0-.83.67-1.5 1.5-1.5h11c.83 0 1.5.67 1.5 1.5v9c0 .83-.67 1.5-1.5 1.5h-11A1.5 1.5 0 0 1 1 12.5v-9ZM2.5 3a.5.5 0 0 0-.5.5V5h12V3.5a.5.5 0 0 0-.5-.5h-11Zm12 3H2v2.5h12V6Zm0 3.5H2v3a.5.5 0 0 0 .5.5h11a.5.5 0 0 0 .5-.5v-3Z\"/>" +
        SvgSuffix);

    public static IHtmlContent Table(int size = 16) => Raw(
        $"<svg class=\"octicon\" xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 16 16\" width=\"{size}\" height=\"{size}\" fill=\"currentColor\" aria-hidden=\"true\">" +
        "<path d=\"M0 1.75C0 .784.784 0 1.75 0h12.5C15.216 0 16 .784 16 1.75v12.5A1.75 1.75 0 0 1 14.25 16H1.75A1.75 1.75 0 0 1 0 14.25ZM1.5 6.5h4v-5h-3.75a.25.25 0 0 0-.25.25Zm5.5-5v5h7.5v-3.75a.25.25 0 0 0-.25-.25ZM1.5 8v6.25c0 .138.112.25.25.25H5.5V8Zm5.5 6.5h7.25a.25.25 0 0 0 .25-.25V8H7Z\"/>" +
        SvgSuffix);

    public static IHtmlContent Key(int size = 16) => Raw(
        $"<svg class=\"octicon\" xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 16 16\" width=\"{size}\" height=\"{size}\" fill=\"currentColor\" aria-hidden=\"true\">" +
        "<path d=\"M0 8a8 8 0 1 1 14.346 4.908l.946.946a.75.75 0 0 1 0 1.06l-.75.75a.75.75 0 0 1-1.06 0L12.5 14.682l-.985.986a.75.75 0 0 1-1.06 0l-.75-.75a.75.75 0 0 1 0-1.06l.986-.986-1.783-1.784A7.962 7.962 0 0 1 0 8Zm8-6.5a6.5 6.5 0 1 0 5.096 10.536l.374-.374-1.25-1.25a.75.75 0 0 1 0-1.06l1.25-1.25a.75.75 0 0 1 1.06 0l.478.478A6.471 6.471 0 0 0 14.5 8 6.5 6.5 0 0 0 8 1.5ZM5.5 6a1.5 1.5 0 1 1 0 3 1.5 1.5 0 0 1 0-3Z\"/>" +
        SvgSuffix);

    public static IHtmlContent Terminal(int size = 16) => Raw(
        $"<svg class=\"octicon\" xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 16 16\" width=\"{size}\" height=\"{size}\" fill=\"currentColor\" aria-hidden=\"true\">" +
        "<path d=\"M0 2.75C0 1.784.784 1 1.75 1h12.5c.966 0 1.75.784 1.75 1.75v10.5A1.75 1.75 0 0 1 14.25 15H1.75A1.75 1.75 0 0 1 0 13.25Zm1.75-.25a.25.25 0 0 0-.25.25v10.5c0 .138.112.25.25.25h12.5a.25.25 0 0 0 .25-.25V2.75a.25.25 0 0 0-.25-.25ZM7.25 10.5h4.5a.75.75 0 0 1 0 1.5h-4.5a.75.75 0 0 1 0-1.5Zm-3.47-5.78a.75.75 0 0 1 1.06 0l3 3a.75.75 0 0 1 0 1.06l-3 3a.75.75 0 1 1-1.06-1.06L6.19 8.25 3.78 5.78a.75.75 0 0 1 0-1.06Z\"/>" +
        SvgSuffix);

    public static IHtmlContent Pulse(int size = 16) => Raw(
        $"<svg class=\"octicon\" xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 16 16\" width=\"{size}\" height=\"{size}\" fill=\"currentColor\" aria-hidden=\"true\">" +
        "<path d=\"M6 2a.75.75 0 0 1 .696.471L10 10.731l1.304-3.26A.75.75 0 0 1 12 7h3.25a.75.75 0 0 1 0 1.5H12.42l-1.724 4.31a.75.75 0 0 1-1.392 0L6 4.269l-1.304 3.26A.75.75 0 0 1 4 8H.75a.75.75 0 0 1 0-1.5H3.58l1.724-4.31A.75.75 0 0 1 6 2Z\"/>" +
        SvgSuffix);

    public static IHtmlContent Zap(int size = 16) => Raw(
        $"<svg class=\"octicon\" xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 16 16\" width=\"{size}\" height=\"{size}\" fill=\"currentColor\" aria-hidden=\"true\">" +
        "<path d=\"M8.75 0a.75.75 0 0 1 .722.545l2.25 8a.75.75 0 0 1-.722.955H8.25v5.75a.75.75 0 0 1-1.332.474l-5.5-7a.75.75 0 0 1 .582-1.224h3.058l1.307-6.012A.75.75 0 0 1 7.09 0h1.66ZM3.81 8.5 7.5 13.197V8.75a.75.75 0 0 1 .75-.75h2.153L8.85 2.5H7.54l-1.307 6.012A.75.75 0 0 1 5.51 9H3.81Z\"/>" +
        SvgSuffix);

    public static IHtmlContent Archive(int size = 16) => Raw(
        $"<svg class=\"octicon\" xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 16 16\" width=\"{size}\" height=\"{size}\" fill=\"currentColor\" aria-hidden=\"true\">" +
        "<path d=\"M2 1.75C2 .784 2.784 0 3.75 0h8.5C13.216 0 14 .784 14 1.75v1.5A1.75 1.75 0 0 1 12.25 5H12v9.25c0 .966-.784 1.75-1.75 1.75h-8.5A1.75 1.75 0 0 1 0 14.25V5h-.25A1.75 1.75 0 0 1 2 3.25ZM3.5 1.75a.25.25 0 0 0-.25.25v1.25h9.5V2a.25.25 0 0 0-.25-.25ZM1.5 5v9.25c0 .138.112.25.25.25h8.5a.25.25 0 0 0 .25-.25V5Zm4 3.25a.75.75 0 0 1 .75-.75h3.5a.75.75 0 0 1 0 1.5h-3.5a.75.75 0 0 1-.75-.75Z\"/>" +
        SvgSuffix);

    public static IHtmlContent Search(int size = 16) => Raw(
        $"<svg class=\"octicon\" xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 16 16\" width=\"{size}\" height=\"{size}\" fill=\"currentColor\" aria-hidden=\"true\">" +
        "<path d=\"m10.68 11.74 3.96 3.96a.75.75 0 1 0 1.06-1.06l-3.96-3.96a6.5 6.5 0 1 0-1.06 1.06ZM6.5 11.5a5 5 0 1 1 0-10 5 5 0 0 1 0 10Z\"/>" +
        SvgSuffix);

    public static IHtmlContent Copy(int size = 16) => Raw(
        $"<svg class=\"octicon\" xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 16 16\" width=\"{size}\" height=\"{size}\" fill=\"currentColor\" aria-hidden=\"true\">" +
        "<path d=\"M0 6.75C0 5.784.784 5 1.75 5h1.5a.75.75 0 0 1 0 1.5h-1.5a.25.25 0 0 0-.25.25v7.5c0 .138.112.25.25.25h7.5a.25.25 0 0 0 .25-.25v-1.5a.75.75 0 0 1 1.5 0v1.5A1.75 1.75 0 0 1 9.25 16h-7.5A1.75 1.75 0 0 1 0 14.25Z\"/><path d=\"M5 1.75C5 .784 5.784 0 6.75 0h7.5C15.216 0 16 .784 16 1.75v7.5A1.75 1.75 0 0 1 14.25 11h-7.5A1.75 1.75 0 0 1 5 9.25Zm1.75-.25a.25.25 0 0 0-.25.25v7.5c0 .138.112.25.25.25h7.5a.25.25 0 0 0 .25-.25v-7.5a.25.25 0 0 0-.25-.25Z\"/>" +
        SvgSuffix);

    public static IHtmlContent Check(int size = 16) => Raw(
        $"<svg class=\"octicon\" xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 16 16\" width=\"{size}\" height=\"{size}\" fill=\"currentColor\" aria-hidden=\"true\">" +
        "<path d=\"M13.78 4.22a.75.75 0 0 1 0 1.06l-7.25 7.25a.75.75 0 0 1-1.06 0L2.22 9.28a.751.751 0 0 1 .018-1.042.751.751 0 0 1 1.042-.018L6 10.94l6.72-6.72a.75.75 0 0 1 1.06 0Z\"/>" +
        SvgSuffix);

    public static IHtmlContent Trash(int size = 16) => Raw(
        $"<svg class=\"octicon\" xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 16 16\" width=\"{size}\" height=\"{size}\" fill=\"currentColor\" aria-hidden=\"true\">" +
        "<path d=\"M11 1.75V3h2.25a.75.75 0 0 1 0 1.5H2.75a.75.75 0 0 1 0-1.5H5V1.75C5 .784 5.784 0 6.75 0h2.5C10.216 0 11 .784 11 1.75ZM4.496 6.675l.66 6.6a.75.75 0 0 0 .744.675h4.2a.75.75 0 0 0 .744-.675l.66-6.6a.75.75 0 1 0-1.492-.15l-.612 6.125h-2.796l-.612-6.125a.75.75 0 0 0-1.496.15ZM6.5 1.5h3V3h-3Z\"/>" +
        SvgSuffix);

    public static IHtmlContent Pencil(int size = 16) => Raw(
        $"<svg class=\"octicon\" xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 16 16\" width=\"{size}\" height=\"{size}\" fill=\"currentColor\" aria-hidden=\"true\">" +
        "<path d=\"M11.013 1.427a1.75 1.75 0 0 1 2.474 0l1.086 1.086a1.75 1.75 0 0 1 0 2.474l-8.61 8.61c-.21.21-.47.364-.756.445l-3.251.93a.75.75 0 0 1-.927-.928l.929-3.25a1.75 1.75 0 0 1 .445-.758l8.61-8.61Zm1.414 1.06a.25.25 0 0 0-.354 0L10.811 3.75l1.439 1.44 1.263-1.263a.25.25 0 0 0 0-.354l-1.086-1.086ZM9.75 4.81l-6.99 6.99a.25.25 0 0 0-.064.108l-.558 1.953 1.953-.558a.249.249 0 0 0 .108-.064l6.99-6.99-1.439-1.44Z\"/>" +
        SvgSuffix);

    public static IHtmlContent Plus(int size = 16) => Raw(
        $"<svg class=\"octicon\" xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 16 16\" width=\"{size}\" height=\"{size}\" fill=\"currentColor\" aria-hidden=\"true\">" +
        "<path d=\"M7.75 2a.75.75 0 0 1 .75.75V7h4.25a.75.75 0 0 1 0 1.5H8.5v4.25a.75.75 0 0 1-1.5 0V8.5H2.75a.75.75 0 0 1 0-1.5H7V2.75A.75.75 0 0 1 7.75 2Z\"/>" +
        SvgSuffix);

    public static IHtmlContent X(int size = 16) => Raw(
        $"<svg class=\"octicon\" xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 16 16\" width=\"{size}\" height=\"{size}\" fill=\"currentColor\" aria-hidden=\"true\">" +
        "<path d=\"M3.72 3.72a.75.75 0 0 1 1.06 0L8 6.94l3.22-3.22a.749.749 0 0 1 1.275.326.749.749 0 0 1-.215.734L9.06 8l3.22 3.22a.749.749 0 0 1-.326 1.275.749.749 0 0 1-.734-.215L8 9.06l-3.22 3.22a.751.751 0 0 1-1.042-.018.751.751 0 0 1-.018-1.042L6.94 8 3.72 4.78a.75.75 0 0 1 0-1.06Z\"/>" +
        SvgSuffix);

    public static IHtmlContent Home(int size = 16) => Raw(
        $"<svg class=\"octicon\" xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 16 16\" width=\"{size}\" height=\"{size}\" fill=\"currentColor\" aria-hidden=\"true\">" +
        "<path d=\"M6.906.664a1.749 1.749 0 0 1 2.187 0l5.25 4.2c.415.332.657.835.657 1.367v7.019A1.75 1.75 0 0 1 13.25 15h-3.5a.75.75 0 0 1-.75-.75V9H7v5.25a.75.75 0 0 1-.75.75h-3.5A1.75 1.75 0 0 1 1 13.25V6.23c0-.531.242-1.034.657-1.366l5.25-4.2Zm1.25 1.171a.25.25 0 0 0-.312 0l-5.25 4.2a.25.25 0 0 0-.094.195v7.02c0 .138.112.25.25.25H5.5V8.25a.75.75 0 0 1 .75-.75h3.5a.75.75 0 0 1 .75.75v6.5h2.75a.25.25 0 0 0 .25-.25V6.23a.25.25 0 0 0-.094-.195Z\"/>" +
        SvgSuffix);

    public static IHtmlContent ChevronDown(int size = 16) => Raw(
        $"<svg class=\"octicon\" xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 16 16\" width=\"{size}\" height=\"{size}\" fill=\"currentColor\" aria-hidden=\"true\">" +
        "<path d=\"M12.78 5.22a.749.749 0 0 1 0 1.06l-4.25 4.25a.749.749 0 0 1-1.06 0L3.22 6.28a.749.749 0 1 1 1.06-1.06L8 8.94l3.72-3.72a.749.749 0 0 1 1.06 0Z\"/>" +
        SvgSuffix);

    public static IHtmlContent ChevronRight(int size = 16) => Raw(
        $"<svg class=\"octicon\" xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 16 16\" width=\"{size}\" height=\"{size}\" fill=\"currentColor\" aria-hidden=\"true\">" +
        "<path d=\"M6.22 3.22a.75.75 0 0 1 1.06 0l4.25 4.25a.75.75 0 0 1 0 1.06l-4.25 4.25a.751.751 0 0 1-1.042-.018.751.751 0 0 1-.018-1.042L9.94 8 6.22 4.28a.75.75 0 0 1 0-1.06Z\"/>" +
        SvgSuffix);

    public static IHtmlContent Hamburger(int size = 16) => Raw(
        $"<svg class=\"octicon\" xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 16 16\" width=\"{size}\" height=\"{size}\" fill=\"currentColor\" aria-hidden=\"true\">" +
        "<path d=\"M1 2.75A.75.75 0 0 1 1.75 2h12.5a.75.75 0 0 1 0 1.5H1.75A.75.75 0 0 1 1 2.75Zm0 5A.75.75 0 0 1 1.75 7h12.5a.75.75 0 0 1 0 1.5H1.75A.75.75 0 0 1 1 7.75ZM1.75 12h12.5a.75.75 0 0 1 0 1.5H1.75a.75.75 0 0 1 0-1.5Z\"/>" +
        SvgSuffix);

    public static IHtmlContent Sliders(int size = 16) => Raw(
        $"<svg class=\"octicon\" xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 16 16\" width=\"{size}\" height=\"{size}\" fill=\"currentColor\" aria-hidden=\"true\">" +
        "<path d=\"M14.25 4.5h-1.32a2.502 2.502 0 0 0-4.86 0H1.75a.75.75 0 0 0 0 1.5h6.32a2.502 2.502 0 0 0 4.86 0h1.32a.75.75 0 0 0 0-1.5ZM10.5 6.25a1 1 0 1 1 0-2 1 1 0 0 1 0 2ZM1.75 10h1.32a2.502 2.502 0 0 0 4.86 0h6.32a.75.75 0 0 0 0-1.5H7.93a2.502 2.502 0 0 0-4.86 0H1.75a.75.75 0 0 0 0 1.5Zm3.75-.25a1 1 0 1 1 0-2 1 1 0 0 1 0 2Z\"/>" +
        SvgSuffix);

    public static IHtmlContent Eye(int size = 16) => Raw(
        $"<svg class=\"octicon\" xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 16 16\" width=\"{size}\" height=\"{size}\" fill=\"currentColor\" aria-hidden=\"true\">" +
        "<path d=\"M8 2c1.981 0 3.671.992 4.933 2.078 1.27 1.091 2.187 2.345 2.637 3.023a1.62 1.62 0 0 1 0 1.798c-.45.678-1.367 1.932-2.637 3.023C11.67 13.008 9.981 14 8 14c-1.981 0-3.671-.992-4.933-2.078C1.797 10.83.88 9.577.43 8.899a1.62 1.62 0 0 1 0-1.798c.45-.678 1.367-1.932 2.637-3.023C4.33 2.992 6.019 2 8 2ZM1.679 7.932a.12.12 0 0 0 0 .136c.329.49 1.107 1.554 2.21 2.504C4.986 11.516 6.353 12.5 8 12.5s3.014-.984 4.111-1.928c1.103-.95 1.881-2.014 2.21-2.504a.12.12 0 0 0 0-.136c-.329-.49-1.107-1.554-2.21-2.504C11.014 4.484 9.647 3.5 8 3.5s-3.014.984-4.111 1.928c-1.103.95-1.881 2.014-2.21 2.504ZM8 5a3 3 0 1 1 0 6 3 3 0 0 1 0-6Zm0 1.5a1.5 1.5 0 1 0 0 3 1.5 1.5 0 0 0 0-3Z\"/>" +
        SvgSuffix);

    public static IHtmlContent Gear(int size = 16) => Raw(
        $"<svg class=\"octicon\" xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 16 16\" width=\"{size}\" height=\"{size}\" fill=\"currentColor\" aria-hidden=\"true\">" +
        "<path d=\"M8 0a8.001 8.001 0 0 1 7.086 4.296.75.75 0 0 1-.295 1.018l-1.026.592c.08.35.127.713.135 1.094h1.35a.75.75 0 0 1 .75.75v1.5a.75.75 0 0 1-.75.75h-1.35a5.53 5.53 0 0 1-.135 1.094l1.026.592a.75.75 0 0 1 .295 1.018A8.001 8.001 0 0 1 8 16a8.001 8.001 0 0 1-7.086-4.296.75.75 0 0 1 .295-1.018l1.026-.592A5.53 5.53 0 0 1 2.1 9.006H.75A.75.75 0 0 1 0 8.256v-1.5a.75.75 0 0 1 .75-.75h1.35c.008-.381.055-.744.135-1.094L1.21 4.32a.75.75 0 0 1-.295-1.018A8.001 8.001 0 0 1 8 0Zm0 5.5a2.5 2.5 0 1 0 0 5 2.5 2.5 0 0 0 0-5Z\"/>" +
        SvgSuffix);

    private static IHtmlContent Raw(string svg) => new HtmlString(svg);
}
