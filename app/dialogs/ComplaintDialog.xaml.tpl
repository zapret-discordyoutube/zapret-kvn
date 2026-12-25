<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <ScrollViewer Tag="wide" VerticalScrollBarVisibility="Auto" HorizontalScrollBarVisibility="Disabled">
    <StackPanel Spacing="16" Margin="0,0,0,8">
      <Border Style="{StaticResource Card}" Padding="24,20">
        <Grid ColumnSpacing="18"><Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
          <Border Width="60" Height="42" CornerRadius="8" Background="#22808080" VerticalAlignment="Center"><Image Source="{Brush FlagImage Server.Country}" Stretch="UniformToFill"/></Border>
          <StackPanel Grid.Column="1" VerticalAlignment="Center" Spacing="2"><TextBlock Text="{Binding Server.Name}" FontSize="18" FontWeight="SemiBold" TextTrimming="CharacterEllipsis"/><TextBlock Text="{Binding Server.Proto}" Style="{StaticResource Muted}"/></StackPanel>
          <StackPanel Grid.Column="2" VerticalAlignment="Center" Spacing="2" Visibility="{Vis Server.HasService}"><TextBlock Text="{Binding Server.ServiceState}" FontSize="18" FontWeight="SemiBold" Foreground="{Brush PingBrush Server.ServiceStateKind}" HorizontalAlignment="Right"/><TextBlock Text="{Binding Server.ServiceChecked}" Style="{StaticResource Muted}" HorizontalAlignment="Right"/></StackPanel>
        </Grid>
      </Border>
      <Border Style="{StaticResource Card}" Padding="24,20" Visibility="{Vis Asking}">
        <StackPanel Spacing="12">
          <TextBlock Text="{Binding Question}" FontSize="16" FontWeight="SemiBold"/>
          <ItemsControl ItemsSource="{Binding Choices}"><ItemsControl.ItemTemplate><DataTemplate>
            <Button Command="{Binding Cmd}" HorizontalAlignment="Stretch" HorizontalContentAlignment="Stretch" Padding="16,10" Margin="0,0,0,8" AutomationProperties.Name="{Binding Word}">
              <Grid><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions><TextBlock Text="{Binding Word}" FontSize="14"/><Icon Grid.Column="1" Glyph="E76C" Size="12" Opacity="0.7" Visibility="{Vis HasMore}"/></Grid>
            </Button>
          </DataTemplate></ItemsControl.ItemTemplate></ItemsControl>
          <Grid ColumnSpacing="10" Visibility="{Vis Typing}"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
            <TextBox Text="{Txt Words}" Hint="Сайт или приложение, можно не писать" MaxLength="100"/><Button Grid.Column="1" Content="Отправить" Command="{Binding SendCmd}" Style="{StaticResource PrimaryButton}" Padding="22,6"/></Grid>
          <Button Content="Назад" Command="{Binding BackCmd}" Visibility="{Vis CanGoBack}" HorizontalAlignment="Left" Padding="16,6"/>
        </StackPanel>
      </Border>
      <Border Style="{StaticResource Card}" Padding="24,20" Visibility="{Vis Sent}">
        <StackPanel Spacing="6"><TextBlock Text="{Binding AnswerTitle}" FontSize="18" FontWeight="SemiBold" Foreground="{Brush PingBrush AnswerKind}"/><TextBlock Text="{Binding AnswerText}" TextWrapping="Wrap" Visibility="{Vis HasAnswerText}"/></StackPanel>
      </Border>
      <Button Command="{Binding SupportCmd}" HorizontalAlignment="Left" Padding="18,9"><StackPanel Orientation="Horizontal" Spacing="8"><Icon Glyph="E8F2" Size="14"/><TextBlock Text="Написать в поддержку"/></StackPanel></Button>
    </StackPanel>
  </ScrollViewer>
</UserControl>
