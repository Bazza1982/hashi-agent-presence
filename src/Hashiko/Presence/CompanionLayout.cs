using System;
using System.Drawing;

namespace Hashiko.Presence;

/// <summary>Geometry for the three DC forms, in physical pixels.</summary>
public static class CompanionLayout
{
    /// <summary>Fraction of the screen width kept free on the left in Half form.</summary>
    public const double HalfFreeFraction = 0.50;

    public static Rectangle For(CompanionForm form, Rectangle screen, AppSettings s)
    {
        switch (form)
        {
            case CompanionForm.Full:
                return screen;

            case CompanionForm.Half:
            {
                var w = (int)Math.Round(screen.Width * (1.0 - HalfFreeFraction));
                return new Rectangle(screen.Right - w, screen.Y, w, screen.Height);
            }

            default:
            {
                var w = Math.Max(240, s.PetWidth);
                var h = (int)Math.Round(w * 9.0 / 16.0);
                const int margin = 12;
                int x = s.PetX, y = s.PetY;
                if (x < 0 || y < 0)
                {
                    switch (s.PetCorner)
                    {
                        case "top_left":
                            x = screen.X + margin;
                            y = screen.Y + margin;
                            break;
                        case "top_right":
                            x = screen.Right - w - margin;
                            y = screen.Y + margin;
                            break;
                        case "bottom_left":
                            x = screen.X + margin;
                            y = screen.Bottom - h - margin;
                            break;
                        default:
                            x = screen.Right - w - margin;
                            y = screen.Bottom - h - margin;
                            break;
                    }
                }
                // keep the pet fully on its screen after resolution changes
                x = Math.Clamp(x, screen.X, Math.Max(screen.X, screen.Right - w));
                y = Math.Clamp(y, screen.Y, Math.Max(screen.Y, screen.Bottom - h));
                return new Rectangle(x, y, w, h);
            }
        }
    }
}
